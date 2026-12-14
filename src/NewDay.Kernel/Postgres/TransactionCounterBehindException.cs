using System.Globalization;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// Migration refused to move the server's transaction counter past the highest transaction id stored in the kernel's
/// tables, because more transactions would be needed than the limit allows (#430). Migration changed nothing. The
/// message names the gap and the manual step (run empty transactions until <c>pg_current_xact_id()</c> passes
/// <see cref="HighestStoredTxId"/>, or migrate with a higher limit); <see cref="Gap"/> and <see cref="HighestStoredTxId"/>
/// appear in it as plain invariant-culture digits.
/// </summary>
public sealed class TransactionCounterBehindException : InvalidOperationException
{
    /// <summary>Creates the exception with a default message.</summary>
    public TransactionCounterBehindException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public TransactionCounterBehindException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public TransactionCounterBehindException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception with the values migration found; the message names the gap and the manual step.</summary>
    /// <param name="highestStoredTxId">The highest transaction id stored in any kernel table, events and cursors included.</param>
    /// <param name="nextTxId">The server's next transaction id when migration checked (<c>pg_snapshot_xmax(pg_current_snapshot())</c>).</param>
    /// <param name="maxTransactionCatchUp">The limit that was exceeded.</param>
    public TransactionCounterBehindException(ulong highestStoredTxId, ulong nextTxId, long maxTransactionCatchUp)
        : base(Describe(highestStoredTxId, nextTxId, maxTransactionCatchUp))
    {
        HighestStoredTxId = highestStoredTxId;
        NextTxId = nextTxId;
        Gap = GapOf(highestStoredTxId, nextTxId);
        MaxTransactionCatchUp = maxTransactionCatchUp;
    }

    /// <summary>The highest transaction id stored in any kernel table, events and cursors included.</summary>
    public ulong HighestStoredTxId { get; }

    /// <summary>The server's next transaction id when migration checked.</summary>
    public ulong NextTxId { get; }

    /// <summary>The transactions needed for the counter to pass <see cref="HighestStoredTxId"/>: <c>HighestStoredTxId - NextTxId + 1</c>.</summary>
    public long Gap { get; }

    /// <summary>The limit that was exceeded.</summary>
    public long MaxTransactionCatchUp { get; }

    private static long GapOf(ulong highestStoredTxId, ulong nextTxId) =>
        highestStoredTxId >= nextTxId ? (long)Math.Min(highestStoredTxId - nextTxId + 1, long.MaxValue) : 0;

    private static string Describe(ulong highestStoredTxId, ulong nextTxId, long maxTransactionCatchUp)
    {
        var highest = highestStoredTxId.ToString(CultureInfo.InvariantCulture);
        var gap = GapOf(highestStoredTxId, nextTxId).ToString(CultureInfo.InvariantCulture);
        return
            $"The database server's transaction counter is behind the books (as after a restore onto another server): the highest transaction id " +
            $"stored in the kernel's tables is {highest}, the server's next id is {nextTxId.ToString(CultureInfo.InvariantCulture)}, so {gap} empty " +
            $"transactions are needed to move the counter past it, more than the limit of {maxTransactionCatchUp.ToString(CultureInfo.InvariantCulture)}. " +
            "Nothing was changed; until the counter is past it, new events would never reach subscribers and read models. Either raise the limit " +
            $"(the setting Database:MaxTransactionCatchUp, or PostgresKernelOptions.MaxTransactionCatchUp) to at least {gap} and migrate again, " +
            $"or advance the counter by hand as in docs/runbooks/local-backup.md: " +
            $"DO $$ BEGIN WHILE pg_current_xact_id() < '{highest}'::xid8 LOOP COMMIT; END LOOP; END $$;";
    }
}
