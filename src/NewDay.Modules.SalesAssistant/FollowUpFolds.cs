using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

/// <summary>The fold of a follow-up stream (spec "Events"): pure, state and event in, state out.</summary>
internal static class FollowUpFolds
{
    /// <summary>Applies one follow-up event.</summary>
    public static FollowUpState? Apply(FollowUpState? state, Event @event) => @event switch
    {
        FollowUpOpened e => new FollowUpState(
            e.FollowUpId, e.KeyId, e.Target, e.Kind, e.SubjectId, e.SubjectKey, e.OwnerId, FollowUpStatus.Open, e.OpenedOn, e.OpenedOn, e.Score, e.Facts,
            null, null, null, null, null, e.Source),
        FollowUpRefreshed e when state is not null => state with { AsOf = e.AsOf, OwnerId = e.OwnerId, Score = e.Score, Facts = e.Facts },
        FollowUpResolved e when state is not null => state with
        {
            Status = FollowUpStatus.Resolved, ClosedOn = e.ResolvedOn, CloseReason = FollowUpCloseReason.ConditionGone, SnoozedUntil = null,
        },
        FollowUpCompleted e when state is not null => state with
        {
            Status = FollowUpStatus.Completed, ClosedOn = e.CompletedOn, CloseReason = FollowUpCloseReason.Done, InteractionId = e.InteractionId, SnoozedUntil = null,
        },
        FollowUpSnoozed e when state is not null => state with { SnoozedUntil = e.Until },
        FollowUpDismissed e when state is not null => state with
        {
            Status = FollowUpStatus.Dismissed, ClosedOn = e.DismissedOn, CloseReason = FollowUpCloseReason.NotRelevant, DismissReason = e.Reason, SnoozedUntil = null,
        },
        FollowUpReopened when state is not null => state with
        {
            Status = FollowUpStatus.Open, SnoozedUntil = null, ClosedOn = null, CloseReason = null, DismissReason = null, InteractionId = null,
        },
        _ => state,
    };
}
