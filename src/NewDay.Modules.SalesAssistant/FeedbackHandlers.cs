using NewDay.Kernel;
using NewDay.Modules.Crm;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// Feedback on follow-ups (docs/specs/sales-assistant.md section 6, decisions 4, 13, 15 and 19): done, snooze, not
/// relevant and reopen. Pure; <c>On</c> is the kernel's UTC date.
/// </summary>
internal static class FeedbackHandlers
{
    /// <summary>The longest snooze, in days after <c>On</c>.</summary>
    public const int MaxSnoozeDays = 365;

    /// <summary><c>follow-up.complete</c> (SA58–SA63): closes the follow-ups of one target with the interaction that was logged.</summary>
    public static Decision Complete(CompleteFollowUps c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var on = c.On.GetValueOrDefault();
        var errors = new List<TypedError>();
        var ids = c.FollowUpIds ?? [];
        if (ids.Count == 0)
        {
            return Decision.Refuse(new TypedError(FollowUpErrors.NotFound, "Name at least one follow-up.", "followUpIds", "follow-ups-named"));
        }

        var states = Load(ids, "followUpIds", requireOpen: true, reads, errors);
        if (states.Select(s => s.Target).Distinct().Count() > 1)
        {
            errors.Add(new TypedError(FollowUpErrors.DifferentTargets, "The follow-ups are about different customers.", "followUpIds", "one-target"));
        }

        var interaction = reads.Get<InteractionState>(CrmStreams.Interaction(company, c.InteractionId));
        if (interaction is null)
        {
            errors.Add(new TypedError(
                CrmErrors.InteractionNotFound,
                $"Interaction {c.InteractionId:D} does not exist.",
                "interactionId",
                "interaction-exists",
                new SuggestedCommand("crm.log-interaction", "Log the call, meeting or email first, in the same plan.")));
        }
        else if (interaction.Kind is not (InteractionKind.Call or InteractionKind.Meeting or InteractionKind.Email))
        {
            errors.Add(new TypedError(FollowUpErrors.InteractionKindInvalid, "Only a call, meeting or email completes a follow-up.", "interactionId", "contact-interaction"));
        }
        else if (states.Count > 0 && errors.Count == 0)
        {
            var target = states[0].Target;
            if (!OfTarget(interaction, target, reads))
            {
                errors.Add(new TypedError(FollowUpErrors.InteractionNotOfTarget, "The interaction is not with this customer.", "interactionId", "interaction-with-target"));
            }
            else if (interaction.OccurredAt is not { } at || CompanyTime.Today(at, Zone(reads)) < states.Max(s => s.OpenedOn))
            {
                errors.Add(new TypedError(FollowUpErrors.InteractionTooOld, "The interaction happened before the follow-up was opened.", "interactionId", "interaction-after-opening"));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var records = new Bookkeeping(reads);
        var decision = Decision.None;
        foreach (var state in states)
        {
            decision = decision.AndEmit(SalesAssistantStreams.FollowUp(company, state.FollowUpId), new FollowUpCompleted(state.FollowUpId, on, c.InteractionId));
            Close(records, state, key => key with { OpenId = null, LastDoneOn = on });
        }

        return records.SaveChanged(decision);
    }

    /// <summary><c>follow-up.snooze</c> (SA64, SA65): hides open follow-ups until a later day, at most 365 days on.</summary>
    public static Decision Snooze(SnoozeFollowUps c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var on = c.On.GetValueOrDefault();
        var errors = new List<TypedError>();
        if (c.Until <= on)
        {
            errors.Add(new TypedError(FollowUpErrors.SnoozeNotInFuture, "Snooze until a later day.", "until", "snooze-after-today"));
        }
        else if (c.Until > on.AddDays(MaxSnoozeDays))
        {
            errors.Add(new TypedError(FollowUpErrors.SnoozeTooLong, "A snooze lasts at most 365 days.", "until", "snooze-at-most-365-days"));
        }

        var ids = c.FollowUpIds ?? [];
        if (ids.Count == 0)
        {
            errors.Add(new TypedError(FollowUpErrors.NotFound, "Name at least one follow-up.", "followUpIds", "follow-ups-named"));
        }

        var states = Load(ids, "followUpIds", requireOpen: true, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var decision = Decision.None;
        foreach (var state in states)
        {
            decision = decision.AndEmit(SalesAssistantStreams.FollowUp(company, state.FollowUpId), new FollowUpSnoozed(state.FollowUpId, c.Until));
        }

        return decision;
    }

    /// <summary><c>follow-up.dismiss</c> (SA66): closes one follow-up as not relevant with a reason code.</summary>
    public static Decision Dismiss(DismissFollowUp c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var on = c.On.GetValueOrDefault();
        var errors = new List<TypedError>();
        var states = Load([c.FollowUpId], "followUpId", requireOpen: true, reads, errors, single: true);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var state = states[0];
        var records = new Bookkeeping(reads);
        var dismissals = records.Dismissals(state.Target.Id, state.Kind);
        dismissals.RemoveAll(d => d.DismissedOn <= on.AddDays(-RecordHandler.WindowDays) || d.FollowUpId == state.FollowUpId);
        dismissals.Add(new DismissalEntry(state.FollowUpId, state.SubjectId, state.SubjectKey, on));
        Close(records, state, key => key with { OpenId = null, LastDismissedOn = on });
        return records.SaveChanged(Decision.Emit(SalesAssistantStreams.FollowUp(company, state.FollowUpId), new FollowUpDismissed(state.FollowUpId, on, c.Reason)));
    }

    /// <summary>
    /// <c>follow-up.reopen</c> (SA67–SA71, SA42): undoes done, not relevant or a snooze, for the key's newest follow-up
    /// only; a resolved follow-up stays resolved.
    /// </summary>
    public static Decision Reopen(ReopenFollowUp c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        var states = Load([c.FollowUpId], "followUpId", requireOpen: false, reads, errors, single: true);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var state = states[0];
        if (state.Status == FollowUpStatus.Resolved)
        {
            return Decision.Refuse(new TypedError(FollowUpErrors.ResolvedNotReopenable, "A follow-up whose reason went away is not reopened.", "followUpId", "resolved-stays-resolved"));
        }

        if (state.Status == FollowUpStatus.Open && state.SnoozedUntil is null)
        {
            return Decision.Refuse(new TypedError(FollowUpErrors.NotClosed, "The follow-up is open and not snoozed.", "followUpId", "reopen-closed-or-snoozed"));
        }

        var records = new Bookkeeping(reads);
        var key = records.Key(state.KeyId);
        if (key is not null && key.LatestId != state.FollowUpId)
        {
            return Decision.Refuse(new TypedError(
                FollowUpErrors.Superseded,
                "A newer follow-up of the same kind and subject exists; only it can be reopened.",
                "followUpId",
                "reopen-newest",
                new SuggestedCommand("follow-up.reopen", "Reopen the newest follow-up of the key instead.")));
        }

        var decision = Decision.Emit(SalesAssistantStreams.FollowUp(company, state.FollowUpId), new FollowUpReopened(state.FollowUpId));
        if (state.Status != FollowUpStatus.Open)
        {
            if (key is not null)
            {
                records.SetKey(state.KeyId, key with { OpenId = state.FollowUpId, LastDoneOn = null, LastDismissedOn = null });
            }

            records.AddOpen(state.KeyId, state.FollowUpId);
            if (state.Status == FollowUpStatus.Dismissed)
            {
                records.Dismissals(state.Target.Id, state.Kind).RemoveAll(d => d.FollowUpId == state.FollowUpId);
            }
        }

        return records.SaveChanged(decision);
    }

    /// <summary>Closes a follow-up in the key and open-set records.</summary>
    private static void Close(Bookkeeping records, FollowUpState state, Func<FollowUpKeyState, FollowUpKeyState> change)
    {
        if (records.Key(state.KeyId) is { } key)
        {
            records.SetKey(state.KeyId, change(key));
        }

        records.RemoveOpen(state.KeyId, state.FollowUpId);
    }

    /// <summary>
    /// The follow-ups named, each existing, (when asked) open, and the caller's own unless it holds <c>crm.manage</c>
    /// (decision 4; an in-process caller without scopes is trusted).
    /// </summary>
    private static List<FollowUpState> Load(IReadOnlyList<Guid> ids, string field, bool requireOpen, IReadContext reads, List<TypedError> errors, bool single = false)
    {
        var context = reads.Context;
        var manages = context.Scopes is null || context.Scopes.Contains(AccountHandlers.ManageScope);
        var person = context.OnBehalfOf?.Id ?? context.Actor.Id;
        var states = new List<FollowUpState>();
        for (var i = 0; i < ids.Count; i++)
        {
            var at = single ? field : FormattableString.Invariant($"{field}[{i}]");
            var state = reads.Get<FollowUpState>(SalesAssistantStreams.FollowUp(context.Company, ids[i]));
            if (state is null)
            {
                errors.Add(new TypedError(FollowUpErrors.NotFound, $"There is no follow-up {ids[i]:D}.", at, "follow-up-exists"));
                continue;
            }

            if (!manages && !string.Equals(state.OwnerId, person, StringComparison.Ordinal))
            {
                errors.Add(new TypedError(FollowUpErrors.NotYours, "This follow-up is on another salesperson's list.", at, "own-follow-ups"));
                continue;
            }

            if (requireOpen && state.Status != FollowUpStatus.Open)
            {
                errors.Add(new TypedError(FollowUpErrors.NotOpen, "The follow-up is not open.", at, "follow-up-open"));
                continue;
            }

            if (states.All(s => s.FollowUpId != state.FollowUpId))
            {
                states.Add(state);
            }
        }

        return states;
    }

    /// <summary>
    /// True when the interaction is with the target (decision 15): on a contact of it, or on an opportunity whose contact
    /// is one (a prospect: the contact itself or a person in it).
    /// </summary>
    private static bool OfTarget(InteractionState interaction, FollowUpTarget target, IReadContext reads)
    {
        var company = reads.Context.Company;
        ContactState? Contact(Guid id) => reads.Get<ContactState>(CrmStreams.Contact(company, id));
        if (Targets.OfContact(interaction.ContactId, Contact) == target)
        {
            return true;
        }

        return interaction.OpportunityId is { } opportunityId
            && reads.Get<OpportunityState>(CrmStreams.Opportunity(company, opportunityId)) is { } opportunity
            && Targets.OfContact(opportunity.ContactId, Contact) == target;
    }

    /// <summary>The company's time zone, or null for UTC.</summary>
    private static string? Zone(IReadContext reads) => reads.Provide(CompanyTime.Zone, new CompanyTimeZoneRequest(reads.Context.Company));
}
