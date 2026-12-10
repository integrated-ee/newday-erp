using Spike.Model;

namespace Spike.Harness;

public enum OutcomeStatus
{
    /// <summary>The command committed in this attempt.</summary>
    Committed,
    /// <summary>The command had already committed earlier (same command id); nothing was written.</summary>
    Duplicate,
    /// <summary>The command definitely did not commit.</summary>
    Failed,
    /// <summary>
    /// The client cannot tell whether the command committed: the connection broke while COMMIT
    /// was in flight. The harness resolves it by resubmitting with the same command id.
    /// </summary>
    Unknown,
}

/// <summary>Outcome of one attempt as the caller sees it.</summary>
public sealed record CommandOutcome(OutcomeStatus Status, int Retries, string? ErrorCode = null)
{
    public bool Committed => Status is OutcomeStatus.Committed or OutcomeStatus.Duplicate;
    public bool Duplicate => Status == OutcomeStatus.Duplicate;
    public bool IsInjected => ErrorCode?.StartsWith(InjectedPrefix, StringComparison.Ordinal) == true;

    /// <summary>Error codes of injected faults start with this, e.g. <c>injected:BackendKill</c>.</summary>
    public const string InjectedPrefix = "injected:";
    /// <summary>A real (not injected) connection failure while COMMIT was in flight.</summary>
    public const string CommitOutcomeUnknown = "commit.outcome-unknown";

    public static CommandOutcome Ok(int retries) => new(OutcomeStatus.Committed, retries);
    public static CommandOutcome Dup() => new(OutcomeStatus.Duplicate, 0);
    public static CommandOutcome Failed(string code, int retries = 0) => new(OutcomeStatus.Failed, retries, code);
    public static CommandOutcome Unknown(string code, int retries = 0) => new(OutcomeStatus.Unknown, retries, code);
}

public sealed record Check(string Name, bool Passed, string Detail);

public sealed record VerificationReport(IReadOnlyList<Check> Checks)
{
    public bool AllPassed => Checks.All(c => c.Passed);
}

public enum CommandStatus { Committed, Failed, Unknown }

/// <summary>
/// Everything the harness saw for one command: what it sent, from which writer in which order,
/// and every attempt's outcome.
/// </summary>
public sealed record CommandRecord(Command Command, string Stream, int Writer, long Sequence, IReadOnlyList<CommandOutcome> Attempts)
{
    /// <summary>Final status. The harness stops resubmitting once a command commits, so the last attempt decides.</summary>
    public CommandStatus Status => Attempts[^1].Status switch
    {
        OutcomeStatus.Committed or OutcomeStatus.Duplicate => CommandStatus.Committed,
        OutcomeStatus.Unknown => CommandStatus.Unknown,
        _ => CommandStatus.Failed,
    };

    /// <summary>Some attempt failed with an injected fault that happens before COMMIT.</summary>
    public bool PreCommitFaultInjected => Attempts.Any(IsPreCommitFault);

    /// <summary>Some attempt's COMMIT reached the server but the injected fault lost the reply.</summary>
    public bool CommitReplyLostInjected => Attempts.Any(IsLostReply);

    /// <summary>Attempts right after an injected pre-commit fault: none of them may find the command committed.</summary>
    public IEnumerable<CommandOutcome> ResubmitsAfterPreCommitFault => After(IsPreCommitFault);

    /// <summary>Attempts right after a lost commit reply (null when none followed): each must find the commit.</summary>
    public IEnumerable<CommandOutcome?> ResubmitsAfterLostReply =>
        Attempts.Select((a, i) => (a, i)).Where(x => IsLostReply(x.a)).Select(x => x.i + 1 < Attempts.Count ? Attempts[x.i + 1] : null);

    private IEnumerable<CommandOutcome> After(Func<CommandOutcome, bool> fault) =>
        Attempts.Take(Attempts.Count - 1).Select((a, i) => (a, i)).Where(x => fault(x.a)).Select(x => Attempts[x.i + 1]);

    private static bool IsPreCommitFault(CommandOutcome a) => a is { Status: OutcomeStatus.Failed, IsInjected: true };
    private static bool IsLostReply(CommandOutcome a) => a is { Status: OutcomeStatus.Unknown, IsInjected: true };
}

/// <summary>
/// What the harness knows for certain after a run, so a path's own claims can be checked against
/// it. Commands whose final outcome is <see cref="CommandStatus.Unknown"/> are the only ones the
/// checks resolve from the store: an unknown command counts as committed iff the store logged it,
/// and then it must have exactly the effects of one commit.
/// </summary>
public sealed record RunLedger(IReadOnlyDictionary<Guid, CommandRecord> Commands)
{
    public IEnumerable<CommandRecord> With(CommandStatus status) => Commands.Values.Where(c => c.Status == status);
}

/// <summary>
/// What every path must write for a committed command, so the checks can catch lost and doubled
/// postings. Paths differ in how they store, never in what they post.
/// </summary>
public static class Expectations
{
    /// <summary>Journal entries one committed command produces (inclusive range).</summary>
    public static (int Min, int Max) JournalEntries(Command command) => command switch
    {
        PostSalesInvoice or PostPurchaseInvoice or PostPayment or PostShipment or PostReceipt => (1, 1),
        RunCostAdjustment => (0, 1),            // nothing to post when the value does not change
        _ => (0, 0),                            // master data, rate imports, period close
    };

    /// <summary>The number series the command's entry must be numbered in, or null for none.</summary>
    public static string? Series(Command command) => command switch
    {
        PostSalesInvoice c => c.Series,
        PostPurchaseInvoice c => c.Series,
        _ => null,
    };
}

/// <summary>
/// A way of executing commands against PostgreSQL. The spike builds several (baseline,
/// own tables two-phase, Marten) and runs the same workloads against each.
/// </summary>
/// <remarks>
/// Contract every path follows so numbers stay comparable:
/// <list type="bullet">
/// <item><description><see cref="ExecuteAsync"/> is idempotent per <see cref="Command.CommandId"/>: a command that
/// committed before returns <see cref="OutcomeStatus.Duplicate"/> and writes nothing.</description></item>
/// <item><description>Return <see cref="OutcomeStatus.Failed"/> only when the command definitely did not commit.
/// A connection error while COMMIT is in flight returns <see cref="OutcomeStatus.Unknown"/> with
/// <see cref="CommandOutcome.CommitOutcomeUnknown"/>, or <c>injected:CommitReplyLost</c> when the
/// fault was injected.</description></item>
/// <item><description>Ask <see cref="RunContext.Faults"/> at each <see cref="FaultPoint"/> and carry the fault out with
/// <see cref="FaultActions"/>; report it as <c>injected:&lt;kind&gt;</c>.</description></item>
/// <item><description>Report path-internal retries with <see cref="PathMetrics.RecordRetry"/> and the time of the
/// statement that writes the contended stock row with <see cref="PathMetrics.HotRowStatementMs"/>
/// (wall time of that statement including any wait for its row lock — an upper bound on lock
/// wait). Real lock waits are sampled by the harness from pg_stat_activity for every path.</description></item>
/// </list>
/// </remarks>
public interface IPostingPath : IAsyncDisposable
{
    string Name { get; }

    /// <summary>Creates the schema and loads master data into an empty database.</summary>
    Task InitializeAsync(string connectionString, SeedData seed, RunContext context, CancellationToken ct);

    Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct);

    /// <summary>Checks the invariants once the run has drained.</summary>
    Task<VerificationReport> VerifyAsync(RunLedger ledger, CancellationToken ct);
}

/// <summary>Where paths report what only they can see, and reach the fault injection.</summary>
public sealed class RunContext(IFaultInjector faults, PathMetrics metrics, NetworkFaultProxy? network = null)
{
    public IFaultInjector Faults { get; } = faults;
    public PathMetrics Metrics { get; } = metrics;
    /// <summary>The TCP proxy every path connection goes through in fault workloads; null otherwise.</summary>
    public NetworkFaultProxy? Network { get; } = network;
}
