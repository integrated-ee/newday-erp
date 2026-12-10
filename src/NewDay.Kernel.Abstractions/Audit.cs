namespace NewDay.Kernel;

/// <summary>
/// The audit record of one committed command: who issued it, for whom, when, what it was decided on
/// and where it came from. The kernel writes one per committed step (including follow-up commands of
/// sync reactors) in the same transaction as the step's events and journal entries, and never changes
/// or deletes it. Simulations and refused commands leave no audit record.
/// </summary>
/// <param name="PlanId">The plan the command committed in.</param>
/// <param name="Step">The command's position in the plan's steps, from 0 (follow-up commands included).</param>
/// <param name="CommandId">The command's id.</param>
/// <param name="CommandName">The command's contract name, e.g. <c>sales.post-invoice</c>.</param>
/// <param name="Command">The command as decided, after defaulters.</param>
/// <param name="Tenant">The tenant.</param>
/// <param name="Company">The company.</param>
/// <param name="Actor">The principal that issued the command (person, agent, plugin or system).</param>
/// <param name="OnBehalfOf">The person the actor acted for, or null.</param>
/// <param name="CorrelationId">The correlation id of the intent, or null.</param>
/// <param name="CommittedAt">When the plan committed (UTC), the same for every step of the plan.</param>
/// <param name="Provenance">The reason and the inputs the command came from; <see cref="Provenance.None"/> when none were given.</param>
/// <param name="PolicyDecisions">The policy decisions that let the command run; empty until policies exist.</param>
/// <param name="Reads">What the decision depended on: the streams, values and number series it read.</param>
/// <param name="Numbers">The numbers it drew.</param>
/// <param name="AuthenticationMethods">
/// How the person behind the actor proved who they are (<see cref="CommandContext.AuthenticationMethods"/>,
/// the provider's <c>amr</c>, e.g. <c>pwd</c> and <c>mfa</c>); null when nothing was proved.
/// </param>
public sealed record AuditRecord(
    Guid PlanId,
    int Step,
    Guid CommandId,
    string CommandName,
    Command Command,
    TenantId Tenant,
    CompanyId Company,
    Actor Actor,
    Actor? OnBehalfOf,
    Guid? CorrelationId,
    DateTimeOffset CommittedAt,
    Provenance Provenance,
    IReadOnlyList<PolicyDecisionRecord> PolicyDecisions,
    IReadOnlyList<AuditRead> Reads,
    IReadOnlyList<DrawnNumber> Numbers,
    IReadOnlyList<string>? AuthenticationMethods = null)
{
    /// <summary>
    /// The warnings the step was accepted with (<see cref="StepResult.Warnings"/>, in order), stored with the commit so a
    /// retry returns them and the activity log, a record's history and explain show them (spec
    /// docs/specs/command-warnings.md, #324); empty when it had none or was committed before warnings were kept.
    /// </summary>
    public IReadOnlyList<TypedError> Warnings { get; init; } = [];
}

/// <summary>The kind of a read in an audit record.</summary>
public enum AuditReadKind
{
    /// <summary>The whole stream at a version (<see cref="VersionRead"/>).</summary>
    Version,

    /// <summary>A value selected from a stream's state (<see cref="ValueRead"/>), e.g. a rate from a dated rate table.</summary>
    Value,

    /// <summary>A number drawn from a series after a last sequence (<see cref="NumberRead"/>).</summary>
    Number,

    /// <summary>
    /// A ledger balance read (<see cref="LedgerBalanceRead"/>, docs/specs/year-end-close.md decision 18): the stream is the
    /// company's period calendar and <see cref="AuditRead.Value"/> a JSON object with <c>from</c>, <c>to</c>, <c>mode</c>,
    /// <c>rows</c> (the row count) and <c>sha256</c> (<see cref="LedgerBalanceRows.Sha256"/>).
    /// </summary>
    LedgerBalance,
}

/// <summary>
/// One read a committed command depended on, in a storable form: the stream, and the version read or
/// the value used. It answers "which data did this decision use", e.g. the VAT rate valid on the
/// posting date and the version of the customer card.
/// </summary>
/// <param name="Kind">The kind of read.</param>
/// <param name="Stream">The stream read; for a number draw, <c>number-series/&lt;series&gt;</c>.</param>
/// <param name="Version">For a version read the stream version the decision observed, earlier steps of its plan included (0 when it was empty); for a number draw the last sequence before the draw; null for a value read.</param>
/// <param name="Value">For a value read the value used, as canonical JSON; null otherwise.</param>
/// <param name="PlanStep">For a version read of a stream an earlier step of the same plan changed, that step (from 0, the last one); null otherwise (#252).</param>
public sealed record AuditRead(AuditReadKind Kind, StreamId Stream, long? Version = null, string? Value = null, int? PlanStep = null);

/// <summary>The outcome of a policy for a command.</summary>
public enum PolicyOutcome
{
    /// <summary>The command may run.</summary>
    Allow,

    /// <summary>The command waited for an approval.</summary>
    RequireApproval,

    /// <summary>The command was denied.</summary>
    Deny,
}

/// <summary>
/// A policy decision recorded with a command. Placeholder for the policy engine: the kernel records
/// none yet, and the shape may grow when policies arrive.
/// </summary>
/// <param name="Policy">The policy's id.</param>
/// <param name="Outcome">What it decided.</param>
/// <param name="Reason">Why, in plain text; optional.</param>
/// <param name="Approver">Who approved, when the outcome required an approval; otherwise null.</param>
public sealed record PolicyDecisionRecord(string Policy, PolicyOutcome Outcome, string? Reason = null, Actor? Approver = null);
