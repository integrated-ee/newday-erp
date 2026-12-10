using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>
/// Handlers of interactions (spec R22–R26): calls, meetings, email notes and tasks on a contact, an
/// opportunity or both. Event-sourced. Times are stored in UTC; notes are free text and decide nothing.
/// </summary>
internal static class InteractionHandlers
{
    public static Decision Log(LogInteraction c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (c.InteractionId == Guid.Empty)
        {
            errors.Add(new TypedError(CrmErrors.InteractionIdRequired, "The new interaction needs an id.", "interactionId", "id-required"));
        }

        if (string.IsNullOrWhiteSpace(c.Subject))
        {
            errors.Add(new TypedError(CrmErrors.InteractionSubjectRequired, "The interaction needs a subject.", "subject", "subject-required"));
        }

        if (c.Kind != InteractionKind.Task && c.OccurredAt is null)
        {
            errors.Add(new TypedError(CrmErrors.InteractionOccurredAtRequired, "A call, meeting or email needs the time it happened.", "occurredAt", "occurred-at-required"));
        }

        if (c.Kind != InteractionKind.Task && c.DueDate is not null)
        {
            errors.Add(new TypedError(CrmErrors.InteractionDueDateForTasksOnly, "Only a task has a due date.", "dueDate", "due-date-for-tasks-only"));
        }

        var contact = c.ContactId is { } id && id != Guid.Empty ? id : (Guid?)null;
        var opportunity = c.OpportunityId is { } o && o != Guid.Empty ? o : (Guid?)null;
        if (contact is null && opportunity is null)
        {
            errors.Add(new TypedError(
                CrmErrors.InteractionContactOrOpportunityRequired,
                "An interaction is logged on a contact, an opportunity or both.",
                "contactId",
                "contact-or-opportunity-required"));
        }

        if (contact is { } k && CrmRules.Contact(k, reads) is null)
        {
            errors.Add(CrmRules.ContactNotFound(k, "contactId"));
        }

        if (opportunity is { } op && CrmRules.Opportunity(op, reads) is null)
        {
            errors.Add(CrmRules.OpportunityNotFound(op, "opportunityId"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = CrmStreams.Interaction(reads.Context.Company, c.InteractionId);
        if (reads.Get<InteractionState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(CrmErrors.InteractionExists, $"Interaction {c.InteractionId:D} already exists.", "interactionId", "interaction-unique"));
        }

        return Decision.Emit(stream, new InteractionLogged(
            c.InteractionId,
            c.Kind,
            c.Subject,
            c.OccurredAt?.ToUniversalTime(),
            contact,
            opportunity,
            CrmRules.Text(c.Notes),
            c.DueDate,
            CrmRules.Text(c.OwnerId) ?? CrmRules.DefaultOwner(reads)));
    }

    public static Decision Complete(CompleteTask c, IReadContext reads)
    {
        if (!CrmRules.CompanyExists(reads))
        {
            return Decision.Refuse(CrmRules.CompanyNotFound());
        }

        var stream = CrmStreams.Interaction(reads.Context.Company, c.InteractionId);
        var state = reads.Get<InteractionState>(stream);
        TypedError? error = state switch
        {
            null => new(CrmErrors.InteractionNotFound, $"Interaction {c.InteractionId:D} does not exist.", "interactionId", "interaction-exists"),
            { Kind: not InteractionKind.Task } => new(CrmErrors.InteractionNotATask, $"Interaction {c.InteractionId:D} is a {state.Kind.ToString().ToLowerInvariant()}, not a task.", "interactionId", "task-only"),
            { CompletedAt: not null } => new(CrmErrors.InteractionTaskAlreadyCompleted, $"Task {c.InteractionId:D} is already completed.", "interactionId", "complete-once"),
            _ => null,
        };

        return error is not null
            ? Decision.Refuse(error)
            : Decision.Emit(stream, new TaskCompleted(c.InteractionId, c.CompletedAt.ToUniversalTime(), CrmRules.Text(c.Outcome)));
    }

    public static InteractionState? Apply(InteractionState? state, Event e) => e switch
    {
        InteractionLogged l => new InteractionState(l.InteractionId, l.Kind, l.Subject, l.OccurredAt, l.ContactId, l.OpportunityId, l.Notes, l.DueDate, l.OwnerId, null, null),
        TaskCompleted t when state is not null => state with { CompletedAt = t.CompletedAt, Outcome = t.Outcome },
        _ => state,
    };
}
