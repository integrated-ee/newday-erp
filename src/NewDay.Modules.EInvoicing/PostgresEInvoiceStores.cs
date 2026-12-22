using NewDay.Host;
using NewDay.Host.EInvoicing;
using NewDay.Kernel;
using Npgsql;
using NpgsqlTypes;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The waiting sends in PostgreSQL (<see cref="EInvoicePollLeaseSchema.SendWaitTable"/>), so they survive a restart and
/// whichever instance sends goes on with them. Every statement names the tenant.
/// </summary>
/// <param name="dataSource">The server's database.</param>
public sealed class PostgresEInvoiceWaitStore(NpgsqlDataSource dataSource) : IEInvoiceWaitStore
{
    private const string Select = $"SELECT stream, version, first_failure_at, next_at, failures, last_error, environment, answered FROM {EInvoicePollLeaseSchema.SendWaitTable} WHERE tenant = @tenant";

    private const string TheEvent = " AND stream = @stream AND version = @version";

    private const string List = Select + """ ORDER BY next_at, first_failure_at, stream COLLATE "C", version""";

    private const string Find = Select + TheEvent;

    private const string Add = $"""
        INSERT INTO {EInvoicePollLeaseSchema.SendWaitTable} AS waiting (tenant, stream, version, first_failure_at, next_at, failures, last_error, environment, answered)
        VALUES (@tenant, @stream, @version, @first, @next, @failures, @error, @environment, @answered)
        ON CONFLICT (tenant, stream, version) DO UPDATE SET answered = waiting.answered OR EXCLUDED.answered
        """;

    private const string Save = Add + """
        ,
            first_failure_at = LEAST(waiting.first_failure_at, EXCLUDED.first_failure_at),
            next_at = EXCLUDED.next_at, failures = EXCLUDED.failures, last_error = EXCLUDED.last_error
        """;

    private const string Remove = $"DELETE FROM {EInvoicePollLeaseSchema.SendWaitTable} WHERE tenant = @tenant" + TheEvent;

    private const string Tenants = $"SELECT tenant FROM {EInvoicePollLeaseSchema.SendWaitTable} GROUP BY tenant ORDER BY min(next_at), tenant";

    /// <summary>
    /// The tenants that have a waiting send, the one whose send is due longest first: a round goes through them in this order,
    /// so a tenant whose sends keep pausing the channel does not hold up another one's for ever.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<IReadOnlyList<TenantId>> TenantsAsync(CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(Tenants);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var tenants = new List<TenantId>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tenants.Add(new TenantId(reader.GetGuid(0)));
        }

        return tenants;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EInvoiceWaiting>> ListAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(List);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        return await RowsAsync(command, tenant, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<EInvoiceWaiting?> FindAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(Find);
        Key(command, tenant, stream, version);
        return (await RowsAsync(command, tenant, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
    }

    /// <inheritdoc />
    public Task AddAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default) => WriteAsync(Add, row, cancellationToken);

    /// <inheritdoc />
    public Task SaveAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default) => WriteAsync(Save, row, cancellationToken);

    /// <inheritdoc />
    public async Task RemoveAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(Remove);
        Key(command, tenant, stream, version);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<EInvoiceWaiting>> RowsAsync(NpgsqlCommand command, TenantId tenant, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<EInvoiceWaiting>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new EInvoiceWaiting(
                tenant,
                StreamId.Parse(reader.GetString(0)),
                reader.GetInt64(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetInt32(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetBoolean(7)));
        }

        return rows;
    }

    private async Task WriteAsync(string sql, EInvoiceWaiting row, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        await using var command = dataSource.CreateCommand(sql);
        Key(command, row.Tenant, row.Stream, row.Version);
        command.Parameters.AddWithValue("first", row.FirstFailureAt.ToUniversalTime());
        command.Parameters.AddWithValue("next", row.NextAt.ToUniversalTime());
        command.Parameters.AddWithValue("failures", row.Failures);
        command.Parameters.AddWithValue("error", EInvoiceCause.Storable(row.LastError));
        command.Parameters.AddWithValue("environment", row.Environment);
        command.Parameters.AddWithValue("answered", row.Answered);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Key(NpgsqlCommand command, TenantId tenant, StreamId stream, long version)
    {
        command.Parameters.AddWithValue("tenant", tenant.Value);
        command.Parameters.AddWithValue("stream", stream.ToString());
        command.Parameters.AddWithValue("version", version);
    }
}

/// <summary>
/// The register copies in PostgreSQL (<see cref="EInvoicePollLeaseSchema.ReceiverTable"/> and
/// <see cref="EInvoicePollLeaseSchema.ReceiverSyncTable"/>), shared by every instance of the server. They hold an operator's
/// list, which is the same for every tenant, so there is no tenant in them (spec e-invoice-channel-seams, decision 7).
/// </summary>
/// <param name="dataSource">The server's database.</param>
public sealed class PostgresEInvoiceReceiverStore(NpgsqlDataSource dataSource) : IEInvoiceReceiverStore
{
    /// <summary>How many seconds one statement of a replacement may take: the longest list that is taken over has two million numbers.</summary>
    private const int ReplaceSeconds = 300;

    private const string Contains = $"""
        SELECT EXISTS (
            SELECT 1 FROM {EInvoicePollLeaseSchema.ReceiverTable}
            WHERE channel = @channel AND environment = @environment AND registration_number = @number)
        """;

    private const string Status = $"""
        SELECT last_success_at, last_attempt_at, receiver_count, error_code, error_message FROM {EInvoicePollLeaseSchema.ReceiverSyncTable}
        WHERE channel = @channel AND environment = @environment
        """;

    private const string Succeeded = $"""
        INSERT INTO {EInvoicePollLeaseSchema.ReceiverSyncTable} (channel, environment, last_success_at, last_attempt_at, receiver_count, error_code, error_message)
        VALUES (@channel, @environment, @at, @at, @count, NULL, NULL)
        ON CONFLICT (channel, environment) DO UPDATE
            SET last_success_at = EXCLUDED.last_success_at, last_attempt_at = EXCLUDED.last_attempt_at, receiver_count = EXCLUDED.receiver_count,
                error_code = NULL, error_message = NULL
        """;

    private const string Failed = $"""
        INSERT INTO {EInvoicePollLeaseSchema.ReceiverSyncTable} (channel, environment, last_success_at, last_attempt_at, receiver_count, error_code, error_message)
        VALUES (@channel, @environment, NULL, @at, 0, @code, @message)
        ON CONFLICT (channel, environment) DO UPDATE
            SET last_attempt_at = EXCLUDED.last_attempt_at, error_code = EXCLUDED.error_code, error_message = EXCLUDED.error_message
        """;

    private const string Drop = $"""
        DELETE FROM {EInvoicePollLeaseSchema.ReceiverTable} AS r
        WHERE r.channel = @channel AND r.environment = @environment
          AND NOT EXISTS (SELECT 1 FROM unnest(@numbers) AS listed(number) WHERE listed.number = r.registration_number)
        """;

    private const string Insert = $"""
        INSERT INTO {EInvoicePollLeaseSchema.ReceiverTable} (channel, environment, registration_number)
        SELECT @channel, @environment, listed.number FROM unnest(@numbers) AS listed(number)
        ON CONFLICT DO NOTHING
        """;

    /// <inheritdoc />
    public async Task<bool> ContainsAsync(string channel, string environment, string registrationNumber, CancellationToken cancellationToken = default)
    {
        await using var command = Of(dataSource.CreateCommand(Contains), channel, environment);
        command.Parameters.AddWithValue("number", registrationNumber);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <inheritdoc />
    public async Task<EInvoiceRegisterStatus> StatusAsync(string channel, string environment, CancellationToken cancellationToken = default)
    {
        await using var command = Of(dataSource.CreateCommand(Status), channel, environment);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new EInvoiceRegisterStatus(
                reader.IsDBNull(0) ? null : reader.GetFieldValue<DateTimeOffset>(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4))
            : new EInvoiceRegisterStatus(null, null, 0, null, null);
    }

    /// <inheritdoc />
    public async Task ReplaceAsync(string channel, string environment, IReadOnlyCollection<string> registrationNumbers, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registrationNumbers);
        var numbers = registrationNumbers.Distinct(StringComparer.Ordinal).ToArray();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // The status first: its row makes two replacements of one copy wait for each other, so neither leaves a mix of both.
        await using (var succeeded = Of(new NpgsqlCommand(Succeeded, connection, transaction) { CommandTimeout = ReplaceSeconds }, channel, environment))
        {
            succeeded.Parameters.AddWithValue("at", at.ToUniversalTime());
            succeeded.Parameters.AddWithValue("count", numbers.Length);
            await succeeded.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Only what changed is written: most of a list is the same from one day to the next.
        foreach (var sql in new[] { Drop, Insert })
        {
            await using var command = Of(new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = ReplaceSeconds }, channel, environment);
            command.Parameters.Add(new NpgsqlParameter("numbers", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = numbers });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RecordFailureAsync(string channel, string environment, EInvoiceProblem error, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(error);
        await using var command = Of(dataSource.CreateCommand(Failed), channel, environment);
        command.Parameters.AddWithValue("at", at.ToUniversalTime());
        command.Parameters.AddWithValue("code", EInvoiceCause.Storable(error.Code));
        command.Parameters.AddWithValue("message", EInvoiceCause.Storable(error.Message));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IAsyncDisposable?> TryLockAsync(string channel, string environment, CancellationToken cancellationToken = default) =>
        await SubscriberLease.TryAcquireAsync(dataSource, $"e-invoicing.register:{channel}:{environment}", cancellationToken).ConfigureAwait(false);

    private static NpgsqlCommand Of(NpgsqlCommand command, string channel, string environment)
    {
        command.Parameters.AddWithValue("channel", channel);
        command.Parameters.AddWithValue("environment", environment);
        return command;
    }
}
