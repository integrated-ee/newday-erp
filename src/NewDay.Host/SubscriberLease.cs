using Npgsql;

namespace NewDay.Host;

/// <summary>
/// A PostgreSQL session advisory lock named after a subscriber (or another job that one instance does at a time), held on its
/// own connection while the work runs. <see cref="AcquireAsync"/> waits (polling) while another instance holds it,
/// <see cref="TryAcquireAsync"/> does not; disposing releases it (closing the connection does too).
/// </summary>
public sealed class SubscriberLease : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly long _key;

    private SubscriberLease(NpgsqlConnection connection, long key)
    {
        _connection = connection;
        _key = key;
    }

    /// <summary>The lock key of a subscriber name: the first 8 bytes of its SHA-256.</summary>
    /// <param name="name">The subscriber's name.</param>
    public static long KeyOf(string name) =>
        BitConverter.ToInt64(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("newday.subscriber:" + name)), 0);

    /// <summary>Waits until the subscriber's lock is free and takes it.</summary>
    /// <param name="dataSource">The database.</param>
    /// <param name="name">The subscriber's name.</param>
    /// <param name="poll">How long to wait between attempts.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public static async Task<SubscriberLease> AcquireAsync(NpgsqlDataSource dataSource, string name, TimeSpan poll, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        var key = KeyOf(name);
        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (!await TryLockAsync(connection, key, cancellationToken).ConfigureAwait(false))
            {
                await Task.Delay(poll, cancellationToken).ConfigureAwait(false);
            }

            return new SubscriberLease(connection, key);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Takes the lock when it is free; null, without waiting, while another instance holds it.</summary>
    /// <param name="dataSource">The database.</param>
    /// <param name="name">What the lock is for.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<SubscriberLease?> TryAcquireAsync(NpgsqlDataSource dataSource, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        var key = KeyOf(name);
        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var held = false;
        try
        {
            held = await TryLockAsync(connection, key, cancellationToken).ConfigureAwait(false);
            return held ? new SubscriberLease(connection, key) : null;
        }
        finally
        {
            if (!held)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, long key, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", connection) { Parameters = { new() { Value = key } } };
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <summary>Releases the lock and closes its connection.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", _connection) { Parameters = { new() { Value = _key } } };
            await command.ExecuteScalarAsync().ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            // The connection is gone, and with it the lock.
        }
        finally
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
