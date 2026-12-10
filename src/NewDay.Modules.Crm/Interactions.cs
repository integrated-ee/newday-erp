using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>What kind of interaction was logged.</summary>
public enum InteractionKind
{
    /// <summary>A phone or video call.</summary>
    Call,

    /// <summary>A meeting.</summary>
    Meeting,

    /// <summary>A note about an email sent or received (no email sync in this slice).</summary>
    Email,

    /// <summary>Something to do, with an optional due date; open until completed.</summary>
    Task,
}

/// <summary>
/// Logs an interaction on a contact, an opportunity or both (spec R22–R26). Event-sourced
/// (<see cref="CrmStreams.Interaction"/>). The notes are free text from a person or an agent; they are
/// never used to decide anything.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InteractionId">The new interaction's id; not empty, unique in the company.</param>
/// <param name="Kind">Call, meeting, email or task.</param>
/// <param name="Subject">A short subject; required.</param>
/// <param name="OccurredAt">When it happened; required except for a task. Stored in UTC.</param>
/// <param name="ContactId">The contact it was with; must exist. At least one of this and <paramref name="OpportunityId"/>.</param>
/// <param name="OpportunityId">The opportunity it is about; must exist.</param>
/// <param name="Notes">Notes; optional.</param>
/// <param name="DueDate">For a task: when it is due; not allowed on other kinds.</param>
/// <param name="OwnerId">The principal id of who did it (or must do the task); null means the person the command is for.</param>
[ContractName("crm.log-interaction")]
[Label("en", "Log interaction")]
[Label("et", "Lisa suhtlus")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record LogInteraction(
    Guid CommandId,
    [Label("en", "Interaction"), Label("et", "Suhtlus"), NewId] Guid InteractionId,
    [Label("en", "Kind"), Label("et", "Liik")] InteractionKind Kind,
    [Label("en", "Subject"), Label("et", "Teema")] string Subject,
    [Label("en", "When"), Label("et", "Millal")] DateTimeOffset? OccurredAt = null,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid? ContactId = null,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] Guid? OpportunityId = null,
    [Label("en", "Notes"), Label("et", "Märkmed")] string? Notes = null,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly? DueDate = null,
    [Label("en", "Owner"), Label("et", "Vastutaja")] string? OwnerId = null) : Command(CommandId);

/// <summary>Completes an open task (spec R25).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InteractionId">The task.</param>
/// <param name="CompletedAt">When it was done (given by the caller); stored in UTC.</param>
/// <param name="Outcome">What came of it; optional.</param>
[ContractName("crm.complete-task")]
[Label("en", "Complete task")]
[Label("et", "Märgi ülesanne tehtuks")]
public sealed record CompleteTask(
    Guid CommandId,
    [Label("en", "Task"), Label("et", "Ülesanne"), Reference(CrmReadNames.Interaction)] Guid InteractionId,
    [Label("en", "Completed at"), Label("et", "Tehtud")] DateTimeOffset CompletedAt,
    [Label("en", "Outcome"), Label("et", "Tulemus")] string? Outcome = null) : Command(CommandId);

/// <summary>An interaction was logged.</summary>
/// <param name="InteractionId">The interaction.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Subject">The subject.</param>
/// <param name="OccurredAt">When it happened (UTC), or null for a task without one.</param>
/// <param name="ContactId">The contact, or null.</param>
/// <param name="OpportunityId">The opportunity, or null.</param>
/// <param name="Notes">The notes, or null.</param>
/// <param name="DueDate">A task's due date, or null.</param>
/// <param name="OwnerId">Who did it or must do it.</param>
[ContractName("crm.interaction-logged")]
[Label("et", "Suhtlus kirja pandud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record InteractionLogged(
    Guid InteractionId,
    InteractionKind Kind,
    string Subject,
    DateTimeOffset? OccurredAt,
    Guid? ContactId,
    Guid? OpportunityId,
    string? Notes,
    DateOnly? DueDate,
    string OwnerId) : Event;

/// <summary>A task was completed.</summary>
/// <param name="InteractionId">The task.</param>
/// <param name="CompletedAt">When (UTC).</param>
/// <param name="Outcome">What came of it, or null.</param>
[ContractName("crm.task-completed")]
[Label("et", "Ülesanne tehtud")]
public sealed record TaskCompleted(Guid InteractionId, DateTimeOffset CompletedAt, string? Outcome) : Event;

/// <summary>The state of an interaction (stream <see cref="CrmStreams.Interaction"/>).</summary>
/// <param name="InteractionId">The interaction.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Subject">The subject.</param>
/// <param name="OccurredAt">When it happened (UTC), or null.</param>
/// <param name="ContactId">The contact, or null.</param>
/// <param name="OpportunityId">The opportunity, or null.</param>
/// <param name="Notes">The notes, or null.</param>
/// <param name="DueDate">A task's due date, or null.</param>
/// <param name="OwnerId">The owner.</param>
/// <param name="CompletedAt">When a task was completed (UTC), or null.</param>
/// <param name="Outcome">A completed task's outcome, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record InteractionState(
    Guid InteractionId,
    InteractionKind Kind,
    string Subject,
    DateTimeOffset? OccurredAt,
    Guid? ContactId,
    Guid? OpportunityId,
    string? Notes,
    DateOnly? DueDate,
    string OwnerId,
    DateTimeOffset? CompletedAt,
    string? Outcome);
