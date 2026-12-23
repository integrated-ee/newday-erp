using Microsoft.Extensions.Logging;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md WL40 (#1061): following the log tells the worker's <see cref="LongWait"/> what failed and what
/// was done. Needs Docker. Written with the code.
/// </summary>
public sealed class LongWaitFollowTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Name = "test.long-wait";

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    [Fact]
    public async Task WL40_a_worker_that_follows_the_log_says_when_one_event_waits_long()
    {
        // [SCENARIO] WL40: an hour passes at each failure. The first event fails three times, so it has waited two hours; the second
        // fails once, and its hour has just begun.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await using var kernel = await PostgresKernel.CreateAsync(database, [new FinanceModule()], new PostgresKernelOptions(), Ct);
        for (var i = 1; i <= 2; i++)
        {
            var company = Guid.NewGuid();
            await GivenAsync(kernel, company, new CreateCompany(Guid.NewGuid(), company, $"Company {i} OÜ", $"1400020{i}", "EUR", "EE", new DateOnly(2026, 1, 1)));
        }

        var log = (await kernel.ReadLogAsync(Ct)).Select(e => e.Position).ToArray();
        await using var lease = await SubscriberLease.AcquireAsync(source, Name, Poll, Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(TimeSpan.FromMinutes(1)); // then the assertions say what is missing
        var clock = new Clock();
        var lines = new Lines();
        var deliveries = new Dictionary<long, int>();

        await Record.ExceptionAsync(() => lease.FollowAsync(
            kernel.Subscriber(Name),
            async (recorded, _) =>
            {
                var delivery = deliveries[recorded.Position] = deliveries.GetValueOrDefault(recorded.Position) + 1;
                if ((recorded.Position == log[0] && delivery <= 3) || (recorded.Position == log[1] && delivery == 1))
                {
                    throw new TimeoutException("injected");
                }

                if (recorded.Position == log[^1])
                {
                    await stop.CancelAsync();
                }
            },
            Poll,
            (_, _) =>
            {
                clock.Now += TimeSpan.FromHours(1);
                return TimeSpan.Zero;
            },
            stop.Token,
            new LongWait(Name, lines, time: clock)));

        Assert.Equal(4, deliveries[log[0]]);
        Assert.Equal(2, deliveries[log[1]]);
        Assert.Equal(2, lines.Said.Count);
        Assert.All(lines.Said, line => Assert.Contains($"position {log[0]} ", line, StringComparison.Ordinal));
    }

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Now { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now.Ticks;
    }

    private sealed class Lines : ILogger
    {
        public List<string> Said { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Said.Add(formatter(state, exception));
    }
}
