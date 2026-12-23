using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

// Events of docs/specs/sales-assistant.md (#582), "Events".

/// <summary>A follow-up was opened.</summary>
/// <param name="FollowUpId">The follow-up.</param>
/// <param name="KeyId">Its key.</param>
/// <param name="Target">The target.</param>
/// <param name="Kind">The kind.</param>
/// <param name="SubjectId">The subject id, or null.</param>
/// <param name="SubjectKey">The subject key, or null.</param>
/// <param name="OwnerId">The owner, or null.</param>
/// <param name="OpenedOn">The recorded day.</param>
/// <param name="Score">The score.</param>
/// <param name="Facts">The facts.</param>
/// <param name="Source">The source that opened it.</param>
[ContractName("follow-up.opened")]
[Label("en", "Follow-up opened")]
[Label("et", "Järelkontakt avatud")]
public sealed record FollowUpOpened(
    Guid FollowUpId,
    Guid KeyId,
    FollowUpTarget Target,
    FollowUpKind Kind,
    [Label("en", "Quote or opportunity"), Label("et", "Pakkumine või müügivõimalus")] Guid? SubjectId,
    string? SubjectKey,
    string? OwnerId,
    DateOnly OpenedOn,
    int Score,
    FollowUpFacts Facts,
    string Source) : Event;

/// <summary>An open follow-up's owner, score or facts changed.</summary>
/// <param name="FollowUpId">The follow-up.</param>
/// <param name="AsOf">The recorded day.</param>
/// <param name="OwnerId">The owner, or null.</param>
/// <param name="Score">The score.</param>
/// <param name="Facts">The facts.</param>
[ContractName("follow-up.refreshed")]
[Label("en", "Follow-up refreshed")]
[Label("et", "Järelkontakt värskendatud")]
public sealed record FollowUpRefreshed(Guid FollowUpId, DateOnly AsOf, string? OwnerId, int Score, FollowUpFacts Facts) : Event;

/// <summary>An open follow-up's reason went away.</summary>
/// <param name="FollowUpId">The follow-up.</param>
/// <param name="ResolvedOn">The recorded day.</param>
[ContractName("follow-up.resolved")]
[Label("en", "Follow-up resolved")]
[Label("et", "Järelkontakt lahenenud")]
public sealed record FollowUpResolved(Guid FollowUpId, DateOnly ResolvedOn) : Event;

/// <summary>A follow-up was done.</summary>
/// <param name="FollowUpId">The follow-up.</param>
/// <param name="CompletedOn">The day.</param>
/// <param name="InteractionId">The interaction.</param>
[ContractName("follow-up.completed")]
[Label("en", "Follow-up done")]
[Label("et", "Järelkontakt tehtud")]
public sealed record FollowUpCompleted(Guid FollowUpId, DateOnly CompletedOn, Guid InteractionId) : Event;

/// <summary>A follow-up was snoozed.</summary>
/// <param name="FollowUpId">The follow-up.</param>
/// <param name="Until">Hidden until this day.</param>
[ContractName("follow-up.snoozed")]
[Label("en", "Follow-up snoozed")]
[Label("et", "Järelkontakt edasi lükatud")]
public sealed record FollowUpSnoozed(Guid FollowUpId, DateOnly Until) : Event;

/// <summary>A follow-up was closed as not relevant.</summary>
/// <param name="FollowUpId">The follow-up.</param>
/// <param name="DismissedOn">The day.</param>
/// <param name="Reason">The reason code.</param>
[ContractName("follow-up.dismissed")]
[Label("en", "Follow-up not relevant")]
[Label("et", "Järelkontakt pole asjakohane")]
public sealed record FollowUpDismissed(Guid FollowUpId, DateOnly DismissedOn, DismissReason Reason) : Event;

/// <summary>A follow-up was reopened.</summary>
/// <param name="FollowUpId">The follow-up.</param>
[ContractName("follow-up.reopened")]
[Label("en", "Follow-up reopened")]
[Label("et", "Järelkontakt uuesti avatud")]
public sealed record FollowUpReopened(Guid FollowUpId) : Event;
