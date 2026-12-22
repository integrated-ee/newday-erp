using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL14: how a worker follows the event
/// log under its lease (<see cref="SubscriberLease.FollowAsync"/>). The workers themselves are in <see cref="WorkerLeaseLossTests"/>.
/// Needs Docker. Written with the code.
/// </summary>
public sealed class SubscriberLeaseFollowTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Name = "test.follow";

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    [Fact]
    public async Task WL14_a_failure_is_told_with_its_number_and_the_event_comes_again()
    {
        // [SCENARIO] WL14: the second event fails twice and the last one once. What succeeds in between starts the count anew.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await using var kernel = await PostgresKernel.CreateAsync(database, [new FinanceModule()], new PostgresKernelOptions(), Ct);
        for (var i = 1; i <= 3; i++)
        {
            var company = Guid.NewGuid();
            await GivenAsync(kernel, company, new CreateCompany(Guid.NewGuid(), company, $"Company {i} OÜ", $"1400010{i}", "EUR", "EE", new DateOnly(2026, 1, 1)));
        }

        var log = (await kernel.ReadLogAsync(Ct)).Select(e => e.Position).ToArray();
        Assert.True(log.Length >= 3, "Test setup: three events.");
        await using var lease = await SubscriberLease.AcquireAsync(source, Name, Poll, Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(TimeSpan.FromMinutes(1)); // an event that never comes again would not stop it; then the assertions say so
        var seen = new List<long>();
        var told = new List<(int Failures, string What)>();

        await Record.ExceptionAsync(() => lease.FollowAsync(
            kernel.Subscriber(Name),
            async (recorded, _) =>
            {
                seen.Add(recorded.Position);
                var delivery = seen.Count(p => p == recorded.Position);
                if ((recorded.Position == log[1] && delivery <= 2) || (recorded.Position == log[^1] && delivery == 1))
                {
                    throw new IOException($"{recorded.Position}, {delivery}");
                }

                if (recorded.Position == log[^1])
                {
                    await stop.CancelAsync();
                }
            },
            Poll,
            (failures, e) =>
            {
                told.Add((failures, e.Message));
                return TimeSpan.Zero;
            },
            stop.Token));

        Assert.Equal([(1, $"{log[1]}, 1"), (2, $"{log[1]}, 2"), (1, $"{log[^1]}, 1")], told);
        Assert.Equal([log[0], log[1], log[1], .. log[1..], log[^1]], seen);
        Assert.Equal(0, await kernel.Subscriber(Name).PollAsync((_, _) => Task.CompletedTask, cancellationToken: Ct));
    }

    [Fact]
    public async Task WL14_a_worker_without_work_asks_in_every_round_and_ends_when_the_lock_is_gone()
    {
        // [SCENARIO] WL14: no event ever comes. Only the question can tell it.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await using var kernel = await PostgresKernel.CreateAsync(database, [new FinanceModule()], new PostgresKernelOptions(), Ct);
        await using var lease = await SubscriberLease.AcquireAsync(source, Name, Poll, Ct);
        var told = new List<Exception>();
        var following = lease.FollowAsync(
            kernel.Subscriber(Name),
            (_, _) => Task.CompletedTask,
            Poll,
            (_, e) =>
            {
                told.Add(e);
                return Poll;
            },
            lease.Lost);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(following.IsCompleted);

        await using (var cut = source.CreateCommand("SELECT count(pg_terminate_backend(pid)) FROM pg_locks WHERE locktype = 'advisory' AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = $1"))
        {
            cut.Parameters.Add(new() { Value = SubscriberLease.KeyOf(Name) });
            Assert.Equal(1L, await cut.ExecuteScalarAsync(Ct));
        }

        var end = await Record.ExceptionAsync(() => following.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.True(end is null or OperationCanceledException, end?.ToString());
        Assert.True(lease.Lost.IsCancellationRequested);
        Assert.Empty(told); // a lock that is gone is no failure
    }
}
