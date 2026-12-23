using System.Data.Common;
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
    /// True for a failure of the database that passes, also when it is wrapped: the database is away or too busy
    /// (<see cref="DbException.IsTransient"/>, such as a lost connection, a failover or a full disk), it takes no writes at the
    /// moment, it ended a statement, conflicts went on for longer than the kernel's own attempts, or the lock table was full. False
    /// for an error that the same command would get each time, such as a value that the database refuses.
    /// </summary>
    /// <param name="failure">What the work failed with.</param>
    public static bool Passes(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return failure switch
        {
            DbException { IsTransient: true } or KernelConflictException or TransientResultException => true,

            // The driver does not count these two. A database is read-only while it is a standby, and some hosts make it so when its
            // disk is nearly full: then nothing can be recorded for anybody. A statement is ended at its time limit, or by a person.
            PostgresException { SqlState: PostgresErrorCodes.ReadOnlySqlTransaction or PostgresErrorCodes.QueryCanceled } => true,
            { InnerException: { } inner } when !ReferenceEquals(inner, failure) => Passes(inner),
            _ => false,
        };
    }
}
