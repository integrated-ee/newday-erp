using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host;

/// <summary>
/// A PostgreSQL session advisory lock named after a subscriber (or another job that one instance does at a time), held on its
/// own connection while the work runs. <see cref="AcquireAsync"/> waits (polling) while another instance holds it,
/// <see cref="TryAcquireAsync"/> does not; disposing releases it (closing the connection does too).
/// <para>
/// PostgreSQL keeps the lock for exactly as long as the connection's session lives. When the connection is cut, by a network
/// fault or a failover, another instance can take the lock while this one still works. So work that two must never do at once
/// asks <see cref="EnsureHeldAsync"/> before each step that others can see, and runs in <see cref="RunWhileHeldAsync"/>, which
/// stops it when the lock is gone and starts it again once the lock is held again.
/// </para>
/// <para>
/// Every background worker with a lease works this way (docs/specs/e-invoice-channel-seams.md, "every worker's lease"): it
/// follows the event log with <see cref="FollowAsync"/>, which asks in every round, and asks again before each outside call and
/// each command, after what the step needs was read. It never asks between a call and the record of its answer.
/// </para>
/// </summary>
public sealed partial class SubscriberLease : IAsyncDisposable
{
    /// <summary>
    /// How many seconds the database has to answer whether the lock is still held, and to take it back. After them the driver
    /// tries to cancel the question and waits for that too, so with a frozen database it takes about half a minute.
    /// </summary>
    private const int AnswerSeconds = 5;

    /// <summary>
    /// Makes PostgreSQL end the session of a holder that vanished without a word, because its machine or the network failed,
    /// after about a minute. The first three are for a connection that was silent then: PostgreSQL asks after 30 seconds, every
    /// 10 from there on, and three questions without an answer are enough. The last one is for an answer that was under way.
    /// Otherwise the operating system's times count, on Linux more than two hours and about 15 minutes, and nobody could take
    /// the lock until then.
    /// </summary>
    private const string EndWhenGone = "SET tcp_keepalives_idle = 30; SET tcp_keepalives_interval = 10; SET tcp_keepalives_count = 3; SET tcp_user_timeout = 60000";

    private readonly NpgsqlDataSource _dataSource;
    private readonly NpgsqlConnection _connection;
    private readonly long _key;
    private readonly CancellationTokenSource _lost = new();

    /// <summary>One question at a time: a connection runs one command at a time.</summary>
    private readonly SemaphoreSlim _asking = new(1, 1);

    private SubscriberLease(NpgsqlDataSource dataSource, NpgsqlConnection connection, long key)
    {
        _dataSource = dataSource;
        _connection = connection;
        _key = key;
        Lost = _lost.Token;
    }

    /// <summary>Cancelled once <see cref="EnsureHeldAsync"/> found the lock gone. Nothing else notices: who never asks never learns it.</summary>
    public CancellationToken Lost { get; }

    /// <summary>The lock key of a subscriber name: the first 8 bytes of its SHA-256.</summary>
    /// <param name="name">The subscriber's name.</param>
    public static long KeyOf(string name) =>
        BitConverter.ToInt64(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("newday.subscriber:" + name)), 0);

    /// <summary>
    /// Waits until the subscriber's lock is free and takes it. Not for a worker: who takes the lock once never learns that it
    /// was lost. A worker runs in <see cref="RunWhileHeldAsync"/>.
    /// </summary>
    /// <param name="dataSource">The database.</param>
    /// <param name="name">The subscriber's name.</param>
    /// <param name="poll">How long to wait between attempts.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public static Task<SubscriberLease> AcquireAsync(NpgsqlDataSource dataSource, string name, TimeSpan poll, CancellationToken cancellationToken) =>
        WaitForAsync(dataSource, name, poll, asks: false, cancellationToken);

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
            return held ? new SubscriberLease(dataSource, connection, key) : null;
        }
        finally
        {
            if (!held)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Runs work that only the holder of the lock may do, until the work ends or the server stops. When the lock is found gone
    /// (<see cref="EnsureHeldAsync"/>) the work's token is cancelled, and once the work has stopped it starts again under a lock
    /// taken anew. While the database cannot be asked for the lock it is asked again, ever less often but at least once a
    /// minute; that never ends the server. A failure of the work is thrown on, unless its token was cancelled: then whatever it
    /// fails with is its end. The lock of a holder that vanished without a word is free again after about a minute.
    /// </summary>
    /// <param name="dataSource">The database.</param>
    /// <param name="name">The subscriber's name.</param>
    /// <param name="poll">How long to wait between attempts while another instance holds the lock.</param>
    /// <param name="work">The work. It gets the lock it runs under, and a token that is cancelled when that is lost or the server stops.</param>
    /// <param name="interrupted">Told each time the work cannot go on: null when the lock was lost, otherwise why it could not be taken, or what the work failed with when the lock was lost.</param>
    /// <param name="stoppingToken">Stops the work and the waiting.</param>
    public static async Task RunWhileHeldAsync(
        NpgsqlDataSource dataSource,
        string name,
        TimeSpan poll,
        Func<SubscriberLease, CancellationToken, Task> work,
        Action<Exception?> interrupted,
        CancellationToken stoppingToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(interrupted);
        var failures = 0;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                SubscriberLease lease;
                try
                {
                    lease = await WaitForAsync(dataSource, name, poll, asks: true, stoppingToken).ConfigureAwait(false);
                    failures = 0;
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    interrupted(e);
                    await Task.Delay(Backoff(poll, ++failures), stoppingToken).ConfigureAwait(false);
                    continue;
                }

                if (await RunUnderAsync(lease, work, interrupted, stoppingToken).ConfigureAwait(false))
                {
                    return;
                }

                // Another instance that waits has the first try.
                await Task.Delay(poll, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>
    /// What a worker logs when <see cref="RunWhileHeldAsync"/> tells it that the work cannot go on, with the failure if there
    /// was one.
    /// </summary>
    /// <param name="logger">The worker's log.</param>
    /// <param name="name">The subscriber's name.</param>
    /// <param name="failure">What <see cref="RunWhileHeldAsync"/> gave.</param>
    public static void LogInterrupted(ILogger logger, string name, Exception? failure) => LogNoLease(logger, name, failure);

    /// <summary>
    /// Delivers the events of the log to a worker until the lock is lost or the server stops. It asks before every poll whether
    /// the lock is still held, also while there is nothing to deliver, so that an idle worker learns of the loss and takes the
    /// lock again. A failure of the handler or of the database never ends the server: it is told and waited out, and then the
    /// event comes again.
    /// </summary>
    /// <param name="subscriber">The worker's subscriber.</param>
    /// <param name="handler">Handles one event. It gets <paramref name="held"/>.</param>
    /// <param name="interval">The wait between empty polls.</param>
    /// <param name="failed">Told every failure, and how many there were in a row; returns how long to wait.</param>
    /// <param name="held">The token that <see cref="RunWhileHeldAsync"/> gave the work.</param>
    /// <param name="wait">Says in the log when one event waits long. A worker keeps the same one over its leases, and gives it always.</param>
    public async Task FollowAsync(
        EventSubscriber subscriber,
        Func<RecordedEvent, CancellationToken, Task> handler,
        TimeSpan interval,
        Func<int, Exception, TimeSpan> failed,
        CancellationToken held,
        LongWait? wait = null)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(failed);
        wait?.LeaseTaken();
        var failures = 0;
        while (!held.IsCancellationRequested)
        {
            RecordedEvent? handling = null;
            try
            {
                await EnsureHeldAsync(held).ConfigureAwait(false);
                var delivered = await subscriber.PollAsync(
                    async (recorded, ct) =>
                    {
                        handling = recorded;
                        await handler(recorded, ct).ConfigureAwait(false);
                        handling = null;
                        wait?.Done(recorded);
                        failures = 0;
                    },
                    cancellationToken: held).ConfigureAwait(false);
                if (delivered == 0)
                {
                    await Task.Delay(interval, held).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (!held.IsCancellationRequested)
            {
                wait?.Failed(handling, e);
                await Task.Delay(failed(++failures, e), held).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Returns when the lock is still held, and throws <see cref="OperationCanceledException"/> when it is gone; <see cref="Lost"/>
    /// is cancelled then as well. The question goes over the lock's own connection: its session is what holds the lock, so an
    /// answer means that nobody else does. No answer counts as gone; that can take about half a minute, and whoever asks waits.
    /// <para>
    /// The answer is true for the moment it is given, and no lock can promise more. In two rare cases another instance can take
    /// the same step all the same: this machine stands still between the answer and the step for longer than the minute after
    /// which PostgreSQL ends its session, or, after a failover, the former primary still answers here while the new one has given
    /// the lock away. A command is committed once even then, because its id says which one it is. A call to somebody outside needs
    /// such a key as well, or it is made twice; an e-mail has none that a mail server heeds.
    /// </para>
    /// </summary>
    /// <param name="cancellationToken">Cancels the question; that says nothing about the lock.</param>
    public async Task EnsureHeldAsync(CancellationToken cancellationToken = default)
    {
        await _asking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Lost.ThrowIfCancellationRequested();
            await using var command = new NpgsqlCommand("SELECT 1", _connection) { CommandTimeout = AnswerSeconds };
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!Lost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            await _lost.CancelAsync().ConfigureAwait(false);
            throw new OperationCanceledException("The connection that held the lock is gone, and the lock with it.", e, Lost);
        }
        finally
        {
            _asking.Release();
        }
    }

    /// <summary>Releases the lock and closes its connection.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", _connection) { Parameters = { new() { Value = _key } }, CommandTimeout = AnswerSeconds };
            await command.ExecuteScalarAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            // Mostly the connection is gone, and the lock with it. If it is not, it must not wait in the pool with the lock on it,
            // where nobody could take the lock: a connection that comes back to a cleared pool is closed.
            _dataSource.Clear();
        }
        finally
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
            _asking.Dispose();
            _lost.Dispose();
        }
    }

    /// <summary>
    /// Waits for the lock and takes it. Only a holder that <paramref name="asks"/> whether it still has the lock is soon taken for
    /// gone (<see cref="EndWhenGone"/>): one that never asks would go on beside the next holder.
    /// </summary>
    private static async Task<SubscriberLease> WaitForAsync(NpgsqlDataSource dataSource, string name, TimeSpan poll, bool asks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        var key = KeyOf(name);
        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (asks)
            {
                // For this session only: a connection that goes back to the pool is reset.
                await using var command = new NpgsqlCommand(EndWhenGone, connection);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            while (!await TryLockAsync(connection, key, cancellationToken).ConfigureAwait(false))
            {
                await Task.Delay(poll, cancellationToken).ConfigureAwait(false);
            }

            return new SubscriberLease(dataSource, connection, key);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Runs the work under one lock and gives that back; false when it was lost, so that the work has to start again.</summary>
    private static async Task<bool> RunUnderAsync(SubscriberLease lease, Func<SubscriberLease, CancellationToken, Task> work, Action<Exception?> interrupted, CancellationToken stoppingToken)
    {
        await using (lease.ConfigureAwait(false))
        {
            using var held = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lease.Lost);
            Exception? failure = null;
            try
            {
                await work(lease, held.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (held.IsCancellationRequested)
            {
                failure = e is OperationCanceledException ? null : e;
            }

            if (!lease.Lost.IsCancellationRequested || stoppingToken.IsCancellationRequested)
            {
                return true;
            }

            interrupted(failure);
            return false;
        }
    }

    /// <summary>The wait after a number of failures in a row: the poll, doubled with each further one, at most a minute.</summary>
    private static TimeSpan Backoff(TimeSpan poll, int failures) =>
        TimeSpan.FromTicks(Math.Min(poll.Ticks << Math.Min(failures - 1, 10), TimeSpan.TicksPerMinute));

    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, long key, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", connection) { Parameters = { new() { Value = key } } };
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    [LoggerMessage(EventId = 4640, Level = LogLevel.Warning, Message = "The worker {Worker} has no lease on this server: the connection that held it was cut, or the database cannot be asked for it. It does nothing until it has the lease again, and then goes on where it stopped")]
    private static partial void LogNoLease(ILogger logger, string worker, Exception? exception);
}
