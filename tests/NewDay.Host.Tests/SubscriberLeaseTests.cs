using System.Collections.Concurrent;
using System.Threading.Channels;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md ES29l2, ES29l3: work that one instance does at a time, under a lock that lasts as long as its
/// connection (<see cref="SubscriberLease.EnsureHeldAsync"/>, <see cref="SubscriberLease.RunWhileHeldAsync"/>). The e-invoicing
/// worker sends this way (ES29l, ES29l1). Needs Docker.
/// </summary>
public sealed class SubscriberLeaseTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Name = "test.work";

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ES29l2_who_asks_learns_that_the_lock_is_gone_with_its_connection()
    {
        // [SCENARIO] ES29l2: PostgreSQL gives the lock to whoever asks next, so the first holder must stop.
        await using var source = NpgsqlDataSource.Create(await postgres.CreateDatabaseAsync());
        await using var lease = await SubscriberLease.AcquireAsync(source, Name, Poll, Ct);
        await lease.EnsureHeldAsync(Ct);
        await lease.EnsureHeldAsync(Ct);
        Assert.Null(await SubscriberLease.TryAcquireAsync(source, Name, Ct));

        await CutAsync(source);

        var gone = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lease.EnsureHeldAsync(Ct));
        Assert.Equal(lease.Lost, gone.CancellationToken);
        Assert.True(lease.Lost.IsCancellationRequested);
        await using var next = await SubscriberLease.TryAcquireAsync(source, Name, Ct);
        Assert.NotNull(next);
        await next.EnsureHeldAsync(Ct);

        // It never comes back by itself, although the database answers.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lease.EnsureHeldAsync(Ct));
        Assert.False(next.Lost.IsCancellationRequested);
    }

    [Fact]
    public async Task ES29l2_a_question_that_is_cancelled_says_nothing_about_the_lock()
    {
        // [SCENARIO] ES29l2: a server that stops while it asks has not lost its lock.
        await using var source = NpgsqlDataSource.Create(await postgres.CreateDatabaseAsync());
        await using var lease = await SubscriberLease.AcquireAsync(source, Name, Poll, Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lease.EnsureHeldAsync(new CancellationToken(canceled: true)));

        Assert.False(lease.Lost.IsCancellationRequested);
        await lease.EnsureHeldAsync(Ct);
    }

    [Fact]
    public async Task ES29l2_work_stops_when_its_lock_is_gone_and_starts_again_under_a_new_one()
    {
        // [SCENARIO] ES29l2, with stopping at the end: that is no failure, and the lock is free at once.
        await using var source = NpgsqlDataSource.Create(await postgres.CreateDatabaseAsync());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var begun = Channel.CreateUnbounded<SubscriberLease>();
        var told = new ConcurrentQueue<Exception?>();
        var running = 0;
        var most = 0;
        var work = SubscriberLease.RunWhileHeldAsync(
            source,
            Name,
            Poll,
            async (lease, held) =>
            {
                most = Math.Max(most, Interlocked.Increment(ref running));
                try
                {
                    begun.Writer.TryWrite(lease);
                    while (true)
                    {
                        await lease.EnsureHeldAsync(held);
                        await Task.Delay(Poll, held);
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref running);
                }
            },
            told.Enqueue,
            stop.Token);
        var first = await NextAsync(begun);

        await CutAsync(source);

        var second = await NextAsync(begun);
        Assert.NotSame(first, second);
        Assert.Equal([null], told);
        Assert.Equal(1, most);
        Assert.Null(await SubscriberLease.TryAcquireAsync(source, Name, Ct));

        await stop.CancelAsync();
        await work.WaitAsync(Patience, Ct);
        await using var other = await SubscriberLease.TryAcquireAsync(source, Name, Ct);
        Assert.NotNull(other);
        Assert.Equal([null], told);
    }

    [Fact]
    public async Task ES29l2_what_the_work_says_when_its_lock_was_lost_is_told_and_does_not_end_the_server()
    {
        // [SCENARIO] ES29l2: work that was interrupted can end in any error. A hosted service that lets it out stops the host.
        await using var source = NpgsqlDataSource.Create(await postgres.CreateDatabaseAsync());
        var told = new ConcurrentQueue<Exception?>();
        var runs = 0;

        await SubscriberLease.RunWhileHeldAsync(
            source,
            Name,
            Poll,
            async (lease, held) =>
            {
                if (++runs > 1)
                {
                    return;
                }

                await CutAsync(source);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lease.EnsureHeldAsync(held));
                throw new IOException("half a page");
            },
            told.Enqueue,
            Ct).WaitAsync(Patience, Ct);

        Assert.Equal(2, runs);
        Assert.IsType<IOException>(Assert.Single(told));
    }

    [Fact]
    public async Task ES29l2_a_failure_of_the_work_itself_is_thrown_on_and_gives_the_lock_back()
    {
        // [SCENARIO] ES29l2: a defect in the work is not hidden by starting it again and again.
        await using var source = NpgsqlDataSource.Create(await postgres.CreateDatabaseAsync());
        var told = new ConcurrentQueue<Exception?>();

        await Assert.ThrowsAsync<IOException>(() => SubscriberLease.RunWhileHeldAsync(source, Name, Poll, (_, _) => throw new IOException("half a page"), told.Enqueue, Ct));

        Assert.Empty(told);
        await using var other = await SubscriberLease.TryAcquireAsync(source, Name, Ct);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task ES29l2_a_database_that_cannot_be_asked_for_the_lock_is_asked_again()
    {
        // [SCENARIO] ES29l2: after a lost connection the database is often away for a while. Here it does not exist yet.
        var name = "later_" + Guid.NewGuid().ToString("N");
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = name }.ConnectionString);
        var begun = Channel.CreateUnbounded<SubscriberLease>();
        var told = new ConcurrentQueue<Exception?>();
        var work = SubscriberLease.RunWhileHeldAsync(
            source,
            Name,
            Poll,
            (lease, _) =>
            {
                begun.Writer.TryWrite(lease);
                return Task.CompletedTask;
            },
            told.Enqueue,
            Ct);
        var until = DateTimeOffset.UtcNow + Patience;
        while (told.Count < 2)
        {
            Assert.True(DateTimeOffset.UtcNow < until, "Not in time: two questions that the database could not answer.");
            await Task.Delay(Poll, Ct);
        }

        Assert.False(work.IsCompleted);
        Assert.All(told, e => Assert.Equal(PostgresErrorCodes.InvalidCatalogName, Assert.IsType<PostgresException>(e).SqlState));

        await postgres.CreateDatabaseAsync(name);

        await NextAsync(begun);
        await work.WaitAsync(Patience, Ct);
    }

    [Fact]
    public async Task ES29l3_the_session_of_a_holder_that_vanished_ends_after_a_minute_when_the_holder_asks()
    {
        // [SCENARIO] ES29l3: a machine or a network that fails closes no connection, so PostgreSQL has to find out by itself. The
        // pool has one connection here and does not reset it, so what the lease set can be read from it afterwards.
        const string aMinute = "30 10 3 60000";
        var database = new NpgsqlConnectionStringBuilder(await postgres.CreateDatabaseAsync()) { MaxPoolSize = 1 };
        await using var asLeft = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(database.ConnectionString) { NoResetOnClose = true }.ConnectionString);

        // A holder that never asks whether it still has the lock would go on beside the next one, so its session is left alone.
        await (await SubscriberLease.AcquireAsync(asLeft, Name, Poll, Ct)).DisposeAsync();
        var system = await TimesAsync(asLeft);
        Assert.NotEqual(aMinute, system);

        await HoldAsync(asLeft);
        Assert.Equal(aMinute, await TimesAsync(asLeft));

        // Whoever gets the connection from the pool after the lease has the system's times again.
        await using var reset = NpgsqlDataSource.Create(database.ConnectionString);
        await HoldAsync(reset);
        Assert.Equal(system, await TimesAsync(reset));

        static Task HoldAsync(NpgsqlDataSource source) =>
            SubscriberLease.RunWhileHeldAsync(source, Name, Poll, (lease, held) => lease.EnsureHeldAsync(held), _ => { }, Ct);
    }

    /// <summary>
    /// When PostgreSQL gives the other end of this connection up: seconds of silence before it asks, seconds between questions,
    /// questions, and milliseconds until what it sent must have arrived.
    /// </summary>
    private static async Task<string?> TimesAsync(NpgsqlDataSource source)
    {
        await using var query = source.CreateCommand("""
            SELECT concat_ws(' ', current_setting('tcp_keepalives_idle'), current_setting('tcp_keepalives_interval'),
                             current_setting('tcp_keepalives_count'), current_setting('tcp_user_timeout'))
            """);
        return (string?)await query.ExecuteScalarAsync(Ct);
    }

    private static async Task<SubscriberLease> NextAsync(Channel<SubscriberLease> begun) =>
        await begun.Reader.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);

    /// <summary>Ends the connection that holds the lock, as a network fault or a failover does.</summary>
    private static async Task CutAsync(NpgsqlDataSource source)
    {
        await using var cut = source.CreateCommand("""
            SELECT count(pg_terminate_backend(pid)) FROM pg_locks
            WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
              AND ((classid::bigint << 32) | objid::bigint) = $1 AND pid <> pg_backend_pid() AND granted
            """);
        cut.Parameters.Add(new() { Value = SubscriberLease.KeyOf(Name) });
        Assert.Equal(1L, await cut.ExecuteScalarAsync(Ct)); // Test setup: one connection held it.
    }
}
