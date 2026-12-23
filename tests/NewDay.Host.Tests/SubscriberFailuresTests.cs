using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "An error that comes each time" (#964): which failures the workers that
/// follow the event log wait for (<see cref="SubscriberFailures"/>). No Docker. Written with the code.
/// </summary>
public sealed class SubscriberFailuresTests
{
    [Theory]
    [InlineData(PostgresErrorCodes.AdminShutdown)] // a failover, or a restart of the database
    [InlineData(PostgresErrorCodes.CrashShutdown)]
    [InlineData(PostgresErrorCodes.CannotConnectNow)]
    [InlineData(PostgresErrorCodes.TooManyConnections)]
    [InlineData(PostgresErrorCodes.DiskFull)]
    [InlineData(PostgresErrorCodes.SerializationFailure)]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.ReadOnlySqlTransaction)] // a standby, or a server whose disk is nearly full
    [InlineData(PostgresErrorCodes.QueryCanceled)] // the server's time limit for a statement
    public void WL17_an_error_that_the_database_gives_for_a_while_passes(string state)
    {
        // [SCENARIO] WL17
        Assert.True(SubscriberFailures.Passes(Answer(state)));
        Assert.True(SubscriberFailures.Passes(new InvalidOperationException("wrapped", Answer(state))));
    }

    [Fact]
    public void WL17_a_lost_connection_endless_conflicts_and_a_full_lock_table_pass()
    {
        // [SCENARIO] WL17: no answer of the database, and what the kernel makes of its answers.
        foreach (var failure in new Exception[]
        {
            new NpgsqlException("injected", new IOException("injected")),
            new NpgsqlException("injected", new TimeoutException("injected")),
            new KernelConflictException("injected"),
            new TransientResultException("injected"),
        })
        {
            Assert.True(SubscriberFailures.Passes(failure), failure.GetType().Name);
            Assert.True(SubscriberFailures.Passes(new InvalidOperationException("wrapped", failure)), failure.GetType().Name + ", wrapped");
        }
    }

    [Theory]
    [InlineData(PostgresErrorCodes.StringDataRightTruncation)]
    [InlineData(PostgresErrorCodes.UntranslatableCharacter)] // a NUL in a text
    [InlineData(PostgresErrorCodes.CheckViolation)]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.InsufficientPrivilege)]
    [InlineData(PostgresErrorCodes.UndefinedTable)]
    [InlineData(PostgresErrorCodes.RaiseException)]
    public void WL17_an_error_that_the_database_would_give_again_does_not_pass(string state)
    {
        // [SCENARIO] WL17
        Assert.False(SubscriberFailures.Passes(Answer(state)));
        Assert.False(SubscriberFailures.Passes(new InvalidOperationException("wrapped", Answer(state))));
    }

    [Fact]
    public void WL17_a_failure_that_is_not_the_databases_does_not_pass() =>
        Assert.False(SubscriberFailures.Passes(new InvalidOperationException("a bug", new ArgumentException("injected"))));

    [Fact]
    public void WL30_a_time_limit_that_ran_out_passes_and_one_of_a_text_pattern_does_not()
    {
        // [SCENARIO] WL30: a lock or a server that did not answer in time may do so later. A pattern takes as long for the same text
        // each time, although .NET gives both the same base type.
        Assert.True(SubscriberFailures.Passes(new TimeoutException("injected")));
        Assert.True(SubscriberFailures.Passes(new InvalidOperationException("wrapped", new TimeoutException("injected"))));
        Assert.False(SubscriberFailures.Passes(new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromSeconds(1))));
        Assert.False(SubscriberFailures.Passes(new InvalidOperationException("wrapped", new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromSeconds(1)))));
    }

    [Fact]
    public void WL30_several_failures_pass_when_any_of_them_does()
    {
        // [SCENARIO] WL30: whichever comes first, also when they are wrapped.
        var (passes, bug) = (Answer(PostgresErrorCodes.AdminShutdown), new InvalidOperationException("a bug"));
        Assert.True(SubscriberFailures.Passes(new AggregateException(passes, bug)));
        Assert.True(SubscriberFailures.Passes(new AggregateException(bug, passes)));
        Assert.True(SubscriberFailures.Passes(new InvalidOperationException("wrapped", new AggregateException(bug, new InvalidOperationException("wrapped", passes)))));
        Assert.False(SubscriberFailures.Passes(new AggregateException(bug, Answer(PostgresErrorCodes.CheckViolation))));
    }

    private static PostgresException Answer(string state) => new("injected", "ERROR", "ERROR", state);
}
