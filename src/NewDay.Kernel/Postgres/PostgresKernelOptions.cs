using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace NewDay.Kernel.Postgres;

/// <summary>Settings of a <see cref="PostgresKernel"/>.</summary>
public sealed class PostgresKernelOptions
{
    /// <summary>Clock for <see cref="RecordedEvent.CommittedAt"/>, log timestamps and the hot-stream window; handlers never see it.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>How many times a plan is decided again after read-set conflicts or deadlocks before the kernel gives up with <see cref="KernelConflictException"/>.</summary>
    public int MaxAttempts { get; init; } = 100;

    /// <summary>Most steps a plan may take including reactor follow-ups (as <see cref="PlanRunner"/>).</summary>
    public int MaxSteps { get; init; } = CommandPlan.DefaultMaxSteps;

    /// <summary>
    /// The most distinct names one plan may touch (docs/specs/slice-4/period-close.md decision 17, #318); a plan over it
    /// is refused <see cref="KernelErrorCodes.PlanTooLarge"/> from phase 1, taking no advisory lock.
    /// </summary>
    public int MaxPlanFootprint { get; init; } = CommandPlan.DefaultMaxPlanFootprint;

    /// <summary>
    /// When true (the default, for local development and tests), the kernel creates or upgrades its
    /// tables on first use with its own connection. Turn it off where the application role must not
    /// own the tables: run <see cref="KernelSchema.MigrateAsync(Npgsql.NpgsqlDataSource, CancellationToken)"/> with an owner role at deployment.
    /// </summary>
    public bool MigrateOnFirstUse { get; init; } = true;

    /// <summary>
    /// The most empty transactions migration on first use may run to move the server's transaction counter past the
    /// highest transaction id stored in the kernel's tables, as after a restore onto another server (#430); further behind,
    /// it refuses with <see cref="TransactionCounterBehindException"/> and changes nothing. 0 never moves the counter (and
    /// refuses only when it is behind). Default <see cref="KernelSchema.DefaultMaxTransactionCatchUp"/>; 0 to
    /// <see cref="KernelSchema.MaxTransactionCatchUpCeiling"/>, otherwise migration throws <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    public long MaxTransactionCatchUp { get; init; } = KernelSchema.DefaultMaxTransactionCatchUp;

    /// <summary>
    /// How plans that touch a hot stream run. The default, <see cref="HotStreamMode.LockFirst"/>, was
    /// decided from the costing spike (#19, #194 item 12): optimistic two-phase reruns cascade on hot
    /// rows under stalls, lock-first contains them.
    /// </summary>
    public HotStreamMode HotStreams { get; init; } = HotStreamMode.LockFirst;

    /// <summary>How long a stream (or number series) stays hot after a read-set conflict on it. Default 10 seconds.</summary>
    public TimeSpan HotStreamWindow { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Where the kernel logs its maintenance work (the first-use build of projections and list indexes, and
    /// <see cref="PostgresKernel.RebuildProjectionsAsync"/>, with their durations). Default: nothing is logged.
    /// </summary>
    public ILogger Logger { get; init; } = NullLogger.Instance;

    /// <summary>
    /// The synchronous projection categories and list indexes the kernel may forget, rows and all, when its database records
    /// them and its catalog does not have them. Null, the default: any of them, because that is how a version retires one
    /// (ADR 0015 item 4). With a collection, also an empty one, the first use and
    /// <see cref="PostgresKernel.RebuildProjectionsAsync"/> refuse any other with <see cref="UnknownProjectionsException"/>
    /// before they build, record or delete anything. For a run by hand (#826): an earlier version started by mistake would
    /// otherwise delete what the version that runs keeps.
    /// </summary>
    public IReadOnlyCollection<string>? ForgettableProjections { get; init; }

    /// <summary>Hooks for tests (failure injection, changes between the phases); null in production.</summary>
    public KernelTestHooks? Hooks { get; init; }

    /// <summary>
    /// Projections of saved records into tables outside the kernel (e.g. the token service's identity tables),
    /// written in the commit transaction after the kernel's own writes: a commit and its projection succeed or fail
    /// together, and nothing else writes those tables. Each sink sees only the records of its categories.
    /// </summary>
    public IReadOnlyList<IRecordCommitSink> RecordSinks { get; init; } = [];

    /// <summary>
    /// The store of the subjects' data keys, outside the tenant database (spec personal-data decision 4). Null (development
    /// and tests): a <see cref="PostgresPersonalDataKeyStore"/> on the database
    /// <see cref="PostgresPersonalDataKeyStore.DefaultConnectionString"/> names, never the tenant database itself.
    /// </summary>
    public IPersonalDataKeyStore? PersonalDataKeys { get; init; }

    /// <summary>
    /// The erasure log, kept outside the tenant database (spec personal-data decision 7). The kernel checks it against the
    /// head its database recorded and replays it at every start, and refuses to start when it is missing, older or
    /// different. Null: the kernel refuses to erase (<see cref="PersonalDataErrorCodes.ErasureLogMissing"/>), and refuses to
    /// start on a database that recorded a log.
    /// </summary>
    public IPersonalDataErasureLog? ErasureLog { get; init; }
}

/// <summary>
/// Projects committed records of some categories into tables of its own, inside the kernel's commit transaction
/// (<see cref="PostgresKernelOptions.RecordSinks"/>). A sink is called only when the plan saved records of its
/// categories. It may write only its own tables; an exception rolls the whole commit back.
/// </summary>
public interface IRecordCommitSink
{
    /// <summary>The record categories it projects, e.g. <c>identity.membership</c>.</summary>
    IReadOnlyCollection<string> Categories { get; }

    /// <summary>Writes the projection of <paramref name="commit"/>'s records.</summary>
    /// <param name="commit">The transaction, the context and the records in the order they were saved.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task WriteAsync(RecordCommit commit, CancellationToken cancellationToken);
}

/// <summary>What a <see cref="IRecordCommitSink"/> projects: records saved by one committing plan.</summary>
/// <param name="Connection">The kernel's connection.</param>
/// <param name="Transaction">The commit transaction; the sink must not commit or roll it back.</param>
/// <param name="Context">The plan's context.</param>
/// <param name="CommittedAt">The commit time (UTC).</param>
/// <param name="Records">The saved records of the sink's categories, in save order.</param>
public sealed record RecordCommit(
    Npgsql.NpgsqlConnection Connection,
    Npgsql.NpgsqlTransaction Transaction,
    CommandContext Context,
    DateTimeOffset CommittedAt,
    IReadOnlyList<CommittedRecord> Records);

/// <summary>One record version saved by a committing plan.</summary>
/// <param name="Record">The record.</param>
/// <param name="Version">The new version.</param>
/// <param name="State">The new state.</param>
/// <param name="CommandId">The command that saved it.</param>
public sealed record CommittedRecord(StreamId Record, long Version, object State, Guid CommandId);

/// <summary>How a plan that touches a hot stream runs; see <see cref="PostgresKernelOptions.HotStreams"/>.</summary>
public enum HotStreamMode
{
    /// <summary>Every plan validates its phase-1 decision in phase 2 and decides again under its locks if a read changed.</summary>
    Optimistic,

    /// <summary>
    /// A plan whose locks include a stream or series that had a read-set conflict within
    /// <see cref="PostgresKernelOptions.HotStreamWindow"/> takes its locks and decides on the locked view;
    /// its phase-1 decision only names the locks. Other plans stay optimistic.
    /// </summary>
    LockFirst,
}

/// <summary>
/// The lock keys that had a read-set conflict recently, each until its window ends, on the kernel's
/// clock (<see cref="PostgresKernelOptions.Time"/>). Thread-safe. Expired keys are dropped when looked
/// at, and all of them whenever the map grows past a bound.
/// </summary>
internal sealed class HotStreamTracker(TimeSpan window, TimeProvider time)
{
    private const int PruneAbove = 10_000;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, DateTimeOffset> _hotUntil = new();

    /// <summary>Marks lock keys hot from now for the window.</summary>
    public void Mark(IEnumerable<long> keys)
    {
        var now = time.GetUtcNow();
        foreach (var key in keys)
        {
            _hotUntil[key] = now + window;
        }

        if (_hotUntil.Count > PruneAbove)
        {
            foreach (var (key, until) in _hotUntil)
            {
                if (until <= now)
                {
                    _hotUntil.TryRemove(new KeyValuePair<long, DateTimeOffset>(key, until));
                }
            }
        }
    }

    /// <summary>True when any lock of the set is hot.</summary>
    public bool AnyHot(LockSet locks)
    {
        var now = time.GetUtcNow();
        var hot = false;
        foreach (var (key, _) in locks.Locks)
        {
            if (_hotUntil.TryGetValue(key, out var until))
            {
                if (until > now)
                {
                    hot = true;
                }
                else
                {
                    _hotUntil.TryRemove(new KeyValuePair<long, DateTimeOffset>(key, until));
                }
            }
        }

        return hot;
    }
}

/// <summary>
/// Points where a test can act inside <see cref="PostgresKernel.ExecuteAsync"/>. A hook that throws
/// makes the call throw the same exception: thrown from <see cref="BetweenPhases"/> or
/// <see cref="BeforeCommit"/> it rolls the transaction back (an injected failure), thrown from
/// <see cref="AfterCommit"/> the plan has committed but the caller never learns it (a lost reply).
/// </summary>
public sealed class KernelTestHooks
{
    /// <summary>Runs after phase 1 decided the plan and before phase 2 takes its locks. Gets the plan and the attempt number (0 first).</summary>
    public Func<CommandPlan, int, CancellationToken, Task>? BetweenPhases { get; init; }

    /// <summary>Runs inside the commit transaction after everything is written (numbers drawn) and before COMMIT. Gets the plan and the attempt number.</summary>
    public Func<CommandPlan, int, CancellationToken, Task>? BeforeCommit { get; init; }

    /// <summary>
    /// Gets the statements of the commit's write batch, in the order they run, just before it runs: a test checks the
    /// order writes take their row locks in (the balance projection's write comes last, #303).
    /// </summary>
    public Action<IReadOnlyList<string>>? CommitBatch { get; init; }

    /// <summary>Runs after COMMIT succeeded, before the result is returned.</summary>
    public Func<CommandPlan, CancellationToken, Task>? AfterCommit { get; init; }

    /// <summary>
    /// Runs after a plan that erased or shredded personal data committed and before the keys are erased and the erasure log
    /// is appended (spec personal-data PD39): a test throws here to model a crash in that window.
    /// </summary>
    public Func<CommandPlan, CancellationToken, Task>? AfterErasureCommit { get; init; }
}

/// <summary>Thrown when a plan keeps conflicting with concurrent commits for <see cref="PostgresKernelOptions.MaxAttempts"/> attempts. Retrying the same plan later is safe.</summary>
public sealed class KernelConflictException : Exception
{
    /// <summary>Creates the exception.</summary>
    public KernelConflictException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public KernelConflictException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public KernelConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A committed journal entry as stored.</summary>
/// <param name="EntryId">The entry's id in the journal; increases in insert order, not gapless.</param>
/// <param name="CommandId">The command that posted it.</param>
/// <param name="Company">The company whose books it is in.</param>
/// <param name="Entry">The entry.</param>
public sealed record PostedJournalEntry(long EntryId, Guid CommandId, CompanyId Company, JournalEntry Entry);
