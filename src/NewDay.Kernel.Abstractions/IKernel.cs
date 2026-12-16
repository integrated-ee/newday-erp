namespace NewDay.Kernel;

/// <summary>
/// The kernel's client API: the only way to change state. Simulate and execute run the same code
/// path (design rule 3) and return the same result shape; a simulation just does not commit. Every
/// surface (REST, MCP, UI, agents, async reactors) goes through this interface.
/// </summary>
public interface IKernel
{
    /// <summary>
    /// Runs a plan without committing: the result shows the events, journal entries, numbers and
    /// errors that executing it now would produce. Numbers are previewed, not consumed.
    /// </summary>
    /// <param name="context">Tenant, company and actor.</param>
    /// <param name="plan">The commands, in order.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs and commits a plan atomically: either every step commits or none does. Later steps see
    /// the effects of earlier ones. Resubmitting the same <see cref="CommandPlan.PlanId"/> returns
    /// the stored result with <see cref="ExecutionResult.Duplicate"/> set.
    /// </summary>
    /// <param name="context">Tenant, company and actor.</param>
    /// <param name="plan">The commands, in order.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default);
}

/// <summary>
/// The plan limit of a running kernel: the most steps one plan may take, reactor follow-ups included. The UI metadata
/// carries it as <c>limits.planMaxSteps</c> (docs/specs/operations-web.md OW58, OW59), so a client never copies the number.
/// </summary>
public interface IPlanLimits
{
    /// <summary>The most steps one plan may take (<see cref="CommandPlan.DefaultMaxSteps"/> unless configured).</summary>
    int MaxSteps { get; }

    /// <summary>
    /// The most distinct names (streams, records, synchronous rows, number series, the period calendar) one plan may
    /// touch, reactor follow-ups and the policy's additions included (docs/specs/slice-4/period-close.md decision 17,
    /// #318). <see cref="CommandPlan.DefaultMaxPlanFootprint"/> unless configured. Not part of the UI metadata.
    /// </summary>
    int MaxPlanFootprint => CommandPlan.DefaultMaxPlanFootprint;
}

/// <summary>Single-command overloads of <see cref="IKernel"/>.</summary>
public static class KernelExtensions
{
    /// <summary>Simulates one command.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="context">Tenant, company and actor.</param>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static Task<ExecutionResult> SimulateAsync(this IKernel kernel, CommandContext context, Command command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return kernel.SimulateAsync(context, CommandPlan.Of(command), cancellationToken);
    }

    /// <summary>Executes one command.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="context">Tenant, company and actor.</param>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static Task<ExecutionResult> ExecuteAsync(this IKernel kernel, CommandContext context, Command command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return kernel.ExecuteAsync(context, CommandPlan.Of(command), cancellationToken);
    }
}

/// <summary>
/// An ordered list of commands that commit together, e.g. an agent's plan "create customer, then
/// post invoice". Each command keeps its own id; <see cref="PlanId"/> is the idempotency key of the whole plan.
/// </summary>
public sealed record CommandPlan
{
    /// <summary>
    /// The default most steps a plan may take, reactor follow-ups included; guards against reactor loops. 250 since the
    /// inventory pack content (ADR 0032, consequences): creating a company and applying a country pack in one plan took
    /// more than the earlier 100.
    /// </summary>
    public const int DefaultMaxSteps = 250;

    /// <summary>
    /// The default most distinct names one plan may touch (docs/specs/slice-4/period-close.md decision 17, #318): a plan
    /// over it is refused <see cref="KernelErrorCodes.PlanTooLarge"/> in simulate and execute alike. Never above 7,800,
    /// the locks a default PostgreSQL server's lock table is sized for.
    /// </summary>
    public const int DefaultMaxPlanFootprint = 5_000;

    /// <summary>Creates a plan.</summary>
    /// <param name="planId">The plan's idempotency key.</param>
    /// <param name="commands">The commands, in order; at least one.</param>
    public CommandPlan(Guid planId, IReadOnlyList<Command> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        if (commands.Count == 0 || commands.Any(c => c is null))
        {
            throw new ArgumentException("A plan needs at least one command and no nulls.", nameof(commands));
        }

        if (commands.Select(c => c.CommandId).Distinct().Count() != commands.Count)
        {
            throw new ArgumentException("Every command in a plan needs its own command id.", nameof(commands));
        }

        PlanId = planId;
        Commands = commands;
    }

    /// <summary>The plan's idempotency key. For a one-command plan it is the command's id.</summary>
    public Guid PlanId { get; }

    /// <summary>The commands, in order.</summary>
    public IReadOnlyList<Command> Commands { get; }

    /// <summary>
    /// The id this plan had before derived ids included the tenant (#254), or null. When a plan was committed under
    /// it, the kernel returns that stored result as a duplicate (<see cref="ExecutionResult.PlanId"/> is this id) and
    /// runs nothing; otherwise the plan runs under <see cref="PlanId"/>. Kernel API only: REST, MCP and the generated
    /// contracts never carry it (spec docs/specs/kernel-ids-audit.md K9–K12).
    /// </summary>
    public Guid? LegacyId { get; init; }

    /// <summary>
    /// True for an add-only plan (spec docs/specs/auto-pack-updates.md section 5): its first command must be marked
    /// <see cref="AddOnlyPlanAttribute"/>, and every later step may only create (no event or record into a stream that
    /// existed when the plan started, no journal entry, no number). The kernel enforces it in simulate as in execute.
    /// Kernel API only: <c>PlanRequest</c> has no such member and the flag is not part of the plan fingerprint.
    /// </summary>
    public bool AddOnly { get; init; }

    /// <summary>A plan whose id is the first command's id.</summary>
    /// <param name="commands">The commands, in order.</param>
    public static CommandPlan Of(params Command[] commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        if (commands.Length == 0 || commands[0] is null)
        {
            throw new ArgumentException("A plan needs at least one command.", nameof(commands));
        }

        return new(commands[0].CommandId, commands);
    }
}

/// <summary>Whether a result comes from a simulation or a commit.</summary>
public enum ExecutionMode
{
    /// <summary>Nothing was committed.</summary>
    Simulate,

    /// <summary>The kernel tried to commit.</summary>
    Execute,
}

/// <summary>The outcome of one command of a plan.</summary>
/// <param name="Command">The command as decided, after defaulters.</param>
/// <param name="Events">Events appended, handler's first, then contributors'.</param>
/// <param name="JournalEntries">Entries posted.</param>
/// <param name="Numbers">Numbers drawn (previewed in a simulation).</param>
/// <param name="Errors">Errors; non-empty means the command was refused.</param>
/// <param name="Reads">The read set: what the decision depended on.</param>
public sealed record StepResult(
    Command Command,
    IReadOnlyList<EmittedEvent> Events,
    IReadOnlyList<JournalEntry> JournalEntries,
    IReadOnlyList<DrawnNumber> Numbers,
    IReadOnlyList<TypedError> Errors,
    IReadOnlyList<RecordedRead> Reads)
{
    /// <summary>True when the command was accepted.</summary>
    public bool Succeeded => Errors.Count == 0;

    /// <summary>Master-data record versions saved (previewed in a simulation), in order.</summary>
    public IReadOnlyList<SavedRecord> Records { get; init; } = [];

    /// <summary>
    /// Warnings the step was accepted with (<see cref="Decision.Warnings"/>), in order; empty for a refused step. The same in
    /// a simulation; stored on the step's audit record, so a duplicate returns the stored warnings (spec
    /// docs/specs/command-warnings.md, #324). A simulation by an agent or a plugin also appends the error execution would
    /// refuse the step with (a missing reason, provenance-and-activity-log PV21; an <see cref="IPersonCommitRule"/>,
    /// numbering-rules decision 26), also to a step the handler refused: only then does a refused step carry warnings.
    /// </summary>
    public IReadOnlyList<TypedError> Warnings { get; init; } = [];

    /// <summary>
    /// The names of the accounts <see cref="JournalEntries"/> post to, as the plan stood after this step (earlier steps
    /// included), by account number; an account without a name is left out (ADR 0013). Display only: the entries keep
    /// account numbers. A stored result returned for a duplicate carries the same names as the first execution (#259):
    /// the PostgreSQL kernel folds them from the log up to the step's cut-off, never from current state.
    /// </summary>
    public IReadOnlyDictionary<string, string> AccountNames { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// The result of simulating or executing a plan. The same shape for both modes, so a caller can show
/// a simulation and then execute exactly that. Steps after the first refused one are not run.
/// </summary>
/// <param name="PlanId">The plan's idempotency key.</param>
/// <param name="Mode">Simulation or execution.</param>
/// <param name="Committed">True when the plan committed (always false for a simulation or a refusal; true for an executed duplicate).</param>
/// <param name="Duplicate">
/// True when the plan (or every command in it) had already committed and this is the stored result.
/// A stored result may come back with empty <see cref="StepResult.Reads"/>: read sets are not persisted; its warnings
/// are (from the audit records, #324).
/// When a single command that committed inside a larger plan is retried alone, only its own step comes
/// back, not the follow-up steps its sync reactors added.
/// </param>
/// <param name="Steps">One result per step that ran, including follow-up commands from sync reactors.</param>
public sealed record ExecutionResult(
    Guid PlanId,
    ExecutionMode Mode,
    bool Committed,
    bool Duplicate,
    IReadOnlyList<StepResult> Steps)
{
    /// <summary>True when every step was accepted.</summary>
    public bool Succeeded => Steps.All(s => s.Succeeded);

    /// <summary>
    /// What the company's policy decided for the plan (spec docs/specs/slice-4/policy-engine.md decision 12); null when
    /// no rule matched and no consequence class applied, i.e. the plan ran as it would without policies.
    /// </summary>
    public PolicyDecision? Policy { get; init; }

    /// <summary>Every event of every step, in order.</summary>
    public IReadOnlyList<EmittedEvent> Events => Steps.SelectMany(s => s.Events).ToArray();

    /// <summary>Every journal entry of every step, in order.</summary>
    public IReadOnlyList<JournalEntry> JournalEntries => Steps.SelectMany(s => s.JournalEntries).ToArray();

    /// <summary>Every number drawn, in order.</summary>
    public IReadOnlyList<DrawnNumber> Numbers => Steps.SelectMany(s => s.Numbers).ToArray();

    /// <summary>Every master-data record version saved, in order.</summary>
    public IReadOnlyList<SavedRecord> Records => Steps.SelectMany(s => s.Records).ToArray();

    /// <summary>Every error, in order.</summary>
    public IReadOnlyList<TypedError> Errors => Steps.SelectMany(s => s.Errors).ToArray();

    /// <summary>Every warning of every step, in order.</summary>
    public IReadOnlyList<TypedError> Warnings => Steps.SelectMany(s => s.Warnings).ToArray();

    /// <summary>
    /// True when the plan did not commit because of a condition of that moment, not of the command: an error
    /// <see cref="KernelErrorCodes.LocksExhausted"/> (docs/specs/slice-4/period-close.md decision 18, "as with a
    /// conflict"). A retry with the same ids may commit, so a caller that records refusals for good (a schedule's
    /// Refused run, an auto-send refusal, an inbox hand-on refusal, a costing outcome) records nothing for such a result
    /// and retries, as it does for an exception. False for a commit, a duplicate and every other refusal, including
    /// <see cref="KernelErrorCodes.PlanTooLarge"/> (deterministic: the same plan on the same state is refused again).
    /// </summary>
    /// <remarks>Stub for the #318 tests (SIGNATURES-318.md): always false until implemented.</remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Stub for the #318 tests; the implementation reads the steps' errors.")]
    public bool IsTransient => false;
}

/// <summary>A committed event with its position, as delivered to subscribers and async reactors.</summary>
/// <param name="Stream">The stream.</param>
/// <param name="Version">The event's version within its stream, starting at 1.</param>
/// <param name="Position">The event's position in the tenant's event log; increases in commit order for conflicting commands.</param>
/// <param name="CommandId">The command that produced it.</param>
/// <param name="ContractName">The event's contract name.</param>
/// <param name="Event">The event.</param>
/// <param name="CommittedAt">When it committed (UTC). Set by the kernel; handlers never see the clock.</param>
public sealed record RecordedEvent(
    StreamId Stream,
    long Version,
    long Position,
    Guid CommandId,
    string ContractName,
    Event Event,
    DateTimeOffset CommittedAt);
