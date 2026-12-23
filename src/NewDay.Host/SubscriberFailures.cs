using System.Data.Common;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host;

/// <summary>
/// Which failures of a worker that follows the event log are waited for (docs/specs/e-invoice-channel-seams.md, "an error that
/// comes each time", #964). The log is one for all tenants and is delivered in order, so an event that comes again holds up
/// everything behind it.
/// <para>
/// A failure that passes is waited for without a limit: nothing behind the event could be done meanwhile either. Any other may
/// come each time. The worker then gives the event a number of attempts, leaves a sign that a person sees, and goes on.
/// </para>
/// </summary>
public static class SubscriberFailures
{
    /// <summary>
    /// True for a failure that passes, also when it is wrapped or one of several: the database is away or too busy
    /// (<see cref="DbException.IsTransient"/>, such as a lost connection, a failover or a full disk), it takes no writes at the
    /// moment, it ended a statement, conflicts went on for longer than the kernel's own attempts, the lock table was full, or a time
    /// limit ran out (<see cref="TimeoutException"/>, #1050). False for an error that the same command would get each time, such as
    /// a value that the database refuses, or a text pattern that takes too long.
    /// </summary>
    /// <param name="failure">What the work failed with.</param>
    public static bool Passes(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return Any(failure, IsOfTheMoment);
    }

    /// <summary>
    /// <see cref="Passes"/>, or any other error of the database: for costing, which gives such an error a few
    /// attempts too, and for work whose earlier part a person must be told of (#1050). The caller limits the attempts, since such an
    /// error may come each time.
    /// </summary>
    /// <param name="failure">What the work failed with.</param>
    public static bool PassesOrIsOfTheDatabase(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return Any(failure, e => e is NpgsqlException || IsOfTheMoment(e));
    }

    /// <summary>Whether it holds for the failure, for one of several, or for one inside it.</summary>
    private static bool Any(Exception failure, Func<Exception, bool> holds) => holds(failure) || failure switch
    {
        AggregateException several => several.InnerExceptions.Any(e => Any(e, holds)),
        { InnerException: { } inner } when !ReferenceEquals(inner, failure) => Any(inner, holds),
        _ => false,
    };

    private static bool IsOfTheMoment(Exception failure) => failure switch
    {
        DbException { IsTransient: true } or KernelConflictException or TransientResultException => true,

        // A pattern takes as long for the same text each time, although .NET counts it as a time limit too.
        TimeoutException and not RegexMatchTimeoutException => true,

        // The driver does not count these two. A database is read-only while it is a standby, and some hosts make it so when its
        // disk is nearly full: then nothing can be recorded for anybody. A statement is ended at its time limit, or by a person.
        PostgresException { SqlState: PostgresErrorCodes.ReadOnlySqlTransaction or PostgresErrorCodes.QueryCanceled } => true,
        _ => false,
    };
}
