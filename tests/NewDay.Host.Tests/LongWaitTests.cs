using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, WL40 (#1061): a worker that waits for one event for an hour says so in the log, and again
/// each hour. Written with the code.
/// </summary>
public sealed class LongWaitTests
{
    private const string Secret = "Mari Maasikas";

    private readonly Clock _clock = new();

    private readonly LineLog _log = new();

    private LongWait Wait() => new("test.worker", _log, time: _clock);

    private static RecordedEvent At(long position) => new(
        StreamId.For("test.thing", Secret), position, position, new Guid($"00000000-0000-4000-8000-{position:D12}"), "test.happened", new Happened(), DateTimeOffset.UnixEpoch);

    private static Exception Failure() => new InvalidOperationException(Secret, new PostgresException(Secret, "FATAL", "FATAL", PostgresErrorCodes.AdminShutdown));

    [Fact]
    public void WL40_an_event_that_waits_for_an_hour_is_logged_once_each_hour_without_any_content()
    {
        // [SCENARIO] WL40: it fails every five minutes for two and a half hours.
        var wait = Wait();
        for (var minutes = 0; minutes <= 150; minutes += 5)
        {
            wait.Failed(At(7), Failure());
            Assert.Equal(minutes / 60, _log.Lines.Count);
            _clock.Pass(TimeSpan.FromMinutes(5));
        }

        Assert.All(_log.Lines, line =>
        {
            Assert.Equal(LogLevel.Error, line.Level);
            Assert.Null(line.Exception);
            Assert.DoesNotContain(Secret, line.Text, StringComparison.Ordinal);
            foreach (var part in new[] { "test.worker", "test.happened", "position 7", At(7).CommandId.ToString(), nameof(InvalidOperationException), nameof(PostgresException), PostgresErrorCodes.AdminShutdown })
            {
                Assert.Contains(part, line.Text, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void WL40_the_hour_begins_anew_with_another_event_and_with_one_that_was_done()
    {
        // [SCENARIO] WL40
        var wait = Wait();
        wait.Failed(At(7), Failure());
        _clock.Pass(TimeSpan.FromMinutes(59));
        wait.Done(At(7));
        wait.Failed(At(8), Failure());
        _clock.Pass(TimeSpan.FromMinutes(59));
        wait.Failed(At(9), Failure());
        _clock.Pass(TimeSpan.FromMinutes(59));
        wait.Failed(At(9), Failure());
        Assert.Empty(_log.Lines);

        _clock.Pass(TimeSpan.FromMinutes(1));
        wait.Failed(At(9), Failure());

        Assert.Contains("position 9", Assert.Single(_log.Lines).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void WL40_while_the_database_is_away_the_event_that_failed_last_still_waits()
    {
        // [SCENARIO] WL40: the log itself cannot be read, so no event is delivered. Without an event nothing is said.
        var wait = Wait();
        wait.Failed(null, Failure());
        _clock.Pass(TimeSpan.FromHours(2));
        wait.Failed(null, Failure());
        Assert.Empty(_log.Lines);

        wait.Failed(At(7), Failure());
        _clock.Pass(TimeSpan.FromHours(1));
        wait.Failed(null, Failure());

        Assert.Contains("position 7", Assert.Single(_log.Lines).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void WL40_under_a_new_lease_an_event_waits_only_when_it_is_delivered_again()
    {
        // [SCENARIO] WL40: another server may have done it meanwhile. When it comes again, its wait goes on.
        var wait = Wait();
        wait.Failed(At(7), Failure());
        _clock.Pass(TimeSpan.FromHours(72));
        wait.LeaseTaken();
        wait.Failed(null, Failure());
        Assert.Empty(_log.Lines);

        wait.Failed(At(7), Failure());

        Assert.Contains("72 h", Assert.Single(_log.Lines).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void WL40_a_failure_that_the_worker_does_not_wait_for_without_a_limit_is_not_told_and_ends_the_hour()
    {
        // [SCENARIO] WL40: a bug uses up attempts, and a wait that the other side asks for is a normal one.
        var wait = Wait();
        for (var hour = 0; hour < 5; hour++)
        {
            wait.Failed(At(7), new InvalidOperationException(Secret));
            _clock.Pass(TimeSpan.FromHours(1));
        }

        wait.Failed(At(7), Failure());
        _clock.Pass(TimeSpan.FromMinutes(59));
        wait.Failed(At(7), Failure());

        Assert.Empty(_log.Lines);
    }

    private sealed record Happened : Event;

    private sealed class Clock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Pass(TimeSpan time) => _ticks += time.Ticks;
    }

    private sealed class LineLog : ILogger
    {
        public List<(LogLevel Level, string Text, Exception? Exception)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, formatter(state, exception), exception));
    }
}
