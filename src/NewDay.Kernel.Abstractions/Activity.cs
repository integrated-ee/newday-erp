namespace NewDay.Kernel;

/// <summary>
/// Marks a command that needs a reason whoever runs it (persons, agents and services; not the system): reversals, credit
/// memos, a manual journal, reopening a period, vendor bank account changes, settings and policy changes, personal-data
/// erasure (spec docs/specs/provenance-and-activity-log.md section 3, #368). The kernel refuses an execution without a
/// reason with <see cref="KernelErrorCodes.ReasonRequired"/> (rule <c>requires-reason</c>) and adds the same code as a
/// warning to a simulation. The reason is <see cref="CommandContext.Provenance"/>'s <see cref="Provenance.Reason"/>, or
/// the text of the command's own reason member named by <see cref="Member"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class RequiresReasonAttribute : Attribute
{
    /// <summary>
    /// The C# name of a <c>string?</c> member of the command whose non-blank text counts as the reason (e.g. a credit
    /// memo's <c>Reason</c>), or null when only the provenance's reason counts.
    /// </summary>
    public string? Member { get; set; }
}

/// <summary>
/// What the activity log lists (spec docs/specs/provenance-and-activity-log.md section 5): audit records of one company,
/// newest first, filtered by the members that are set. Null members do not filter.
/// </summary>
public sealed record ActivityQuery
{
    /// <summary>The most audit records a filtering scan examines for one page; past it the page ends early with a cursor (PV77).</summary>
    public const int ScanBudget = 5000;

    /// <summary>The largest page.</summary>
    public const int MaxLimit = 500;

    /// <summary>No filter: every audit record of the company.</summary>
    public static ActivityQuery All { get; } = new();

    /// <summary>Only commands issued by this kind of principal.</summary>
    public ActorKind? ActorKind { get; init; }

    /// <summary>Only commands issued by this principal (<see cref="Actor.Id"/>).</summary>
    public string? ActorId { get; init; }

    /// <summary>Only commands issued on behalf of this person (<see cref="CommandContext.OnBehalfOf"/>'s id).</summary>
    public string? OnBehalfOfId { get; init; }

    /// <summary>Only commands of this contract name.</summary>
    public string? CommandName { get; init; }

    /// <summary>Only commands that appended events to, or saved a version of, this stream.</summary>
    public StreamId? Record { get; init; }

    /// <summary>Only commands committed at or after this instant (UTC).</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only commands committed before this instant (UTC, exclusive).</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>True: only commands whose provenance has a reason; false: only those without.</summary>
    public bool? HasReason { get; init; }

    /// <summary>
    /// True: only commands accepted with warnings (<see cref="AuditRecord.Warnings"/> not empty); false: only those without
    /// (a record committed before warnings were kept counts as without). Checked on each record examined, no index (spec
    /// docs/specs/command-warnings.md decision 7).
    /// </summary>
    public bool? HasWarnings { get; init; }
}

/// <summary>One row of the activity log: an audit record and what it changed.</summary>
/// <param name="Audit">The audit record, as the kernel reads it (sealed personal data reads as the placeholder once erased).</param>
/// <param name="Streams">The streams the command appended events to or saved versions of, in order, each once.</param>
/// <param name="DocumentNo">The document number of the first journal entry it posted, or null.</param>
public sealed record ActivityEntry(AuditRecord Audit, IReadOnlyList<StreamId> Streams, string? DocumentNo);

/// <summary>A page of the activity log.</summary>
/// <param name="Entries">The rows, newest first.</param>
/// <param name="Next">The cursor of the next page (opaque, bound to the query it was made for), or null on the last page.</param>
public sealed record ActivityPage(IReadOnlyList<ActivityEntry> Entries, string? Next);


/// <summary>One subject a stored provenance's free text is sealed for, with the key kind (spec provenance-and-activity-log section 7).</summary>
/// <param name="Subject">The subject in its text form <c>{kind}:{id}</c>.</param>
/// <param name="Key">The subject's key the text is sealed with: the kind of the data the step itself seals for the subject.</param>
public sealed record ProvenanceSeal([AgentVisible(TrustReasons.CompanyText)] string Subject, PersonalDataKeyKind Key);

/// <summary>
/// A stored value that carries a provenance whose reason and source labels are personal data of the subjects it lists
/// (an approval request, its event and state): they are sealed, opened and hidden with those subjects' keys like any
/// personal text, one subject after another (review M2 of #368, PV93).
/// </summary>
public interface IProvenanceCarrier
{
    /// <summary>The provenance, or null.</summary>
    Provenance? Provenance { get; }

    /// <summary>The subjects its free text is sealed for, in sealing order; null or empty for none.</summary>
    IReadOnlyList<ProvenanceSeal>? ProvenanceSealedFor { get; }
}

/// <summary>
/// A kind of input a caller may name as a provenance source (spec docs/specs/provenance-and-activity-log.md section 1),
/// declared by the module that holds such inputs (<see cref="IModuleBuilder.SourceKind"/>).
/// </summary>
/// <param name="Kind">The kind: lowercase letters, digits and '-', e.g. <c>bank-entry</c>.</param>
/// <param name="Exists">True when the scope's company holds an input of this kind with the id.</param>
public sealed record SourceKindDefinition(string Kind, Func<ReadScope, string, CancellationToken, Task<bool>> Exists)
{
    /// <summary>
    /// The kinds the kernel and its in-process workers use for evidence they vouch for; a surface never accepts them
    /// from a caller (PV2, PV8).
    /// </summary>
    public static IReadOnlyList<string> Vouched { get; } = ["event", "email", "schedule", "exchange-rates", "country-pack"];
}
