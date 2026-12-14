using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Crm;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>
/// docs/specs/sales-assistant.md section 6, feedback (SA58–SA71, decisions 4, 13, 15), and section 4's mutes on the
/// kernel (SA39–SA42).
/// </summary>
public sealed class FeedbackTests
{
    private static readonly Guid Sq12Key = KeyId(K, FollowUpKind.QuoteFollowUp, Sq12);
    private static readonly Guid TKey = KeyId(T, FollowUpKind.OrderRhythm);
    private static readonly Guid Sq12First = FollowUpId(Sq12Key, 1);
    private static readonly Guid TFirst = FollowUpId(TKey, 1);

    private static SaWorld Sa43()
    {
        var w = SaWorld.Create().Sa43Givens();
        w.RecordDay(Dec(13));
        return w;
    }

    private static LogInteraction Call(Guid id, Guid? contact, DateTimeOffset at, InteractionKind kind = InteractionKind.Call, Guid? opportunity = null, string subject = "Asked about SQ-12") =>
        new(Id(), id, kind, subject, at, contact, opportunity);

    /// <summary>The sales assistant's own events and records, as JSON: where no CRM text may go (decision 15).</summary>
    private static string OwnData(SaWorld w) =>
        Json(new
        {
            events = w.Kernel.Log.Where(e => e.Stream.Category.StartsWith("sales-assistant.", StringComparison.Ordinal)).Select(e => (object)e.Event).ToArray(),
            records = w.Kernel.RecordVersions.Where(v => v.Record.Category.StartsWith("sales-assistant.", StringComparison.Ordinal)).Select(v => v.State).ToArray(),
        });

    // ---- done --------------------------------------------------------------------------------------------------------

    [Fact]
    public void SA58_Done_is_a_plan_of_log_interaction_then_complete_and_no_CRM_text_enters_the_sales_assistant()
    {
        var w = Sa43();
        var i1 = Id();

        var result = w.Try(AnnaCtx, Call(i1, MariKask, Utc(Dec(13), 10)), new CompleteFollowUps(Id(), [Sq12First], i1));

        Assert.True(result.Committed, Json(result.Errors.Select(e => new { e.Code, e.Field })));
        Assert.Single(EventsOf<InteractionLogged>(result));
        Assert.Equal(Json(new FollowUpCompleted(Sq12First, Dec(13), i1)), Json(Assert.Single(EventsOf<FollowUpCompleted>(result))));
        Assert.Equal((FollowUpStatus.Completed, (DateOnly?)Dec(13), (FollowUpCloseReason?)FollowUpCloseReason.Done, (Guid?)i1), w.FollowUp(Sq12First) is var s ? (s.Status, s.ClosedOn, s.CloseReason, s.InteractionId) : default);
        Assert.Equal(new FollowUpKeyState(null, Sq12First, 1, Dec(13), null), w.State<FollowUpKeyState>(KeyStream(Sq12Key)));
        Assert.DoesNotContain(new OpenEntry(Sq12Key, Sq12First), w.State<OpenFollowUpsState>(OpenStream(Bucket(Sq12Key)))?.Open ?? []);
        Assert.DoesNotContain("Asked about", OwnData(w), StringComparison.Ordinal);
    }

    [Fact]
    public void SA59_one_meeting_completes_both_of_Ks_follow_ups()
    {
        var w = SaWorld.Create();
        w.Sq12();
        w.Sq13();
        w.RecordDay(Dec(13));
        var sq13 = FollowUpId(KeyId(K, FollowUpKind.QuoteExpiring, Sq13), 1);
        var meeting = Id();

        var result = w.Try(AnnaCtx, Call(meeting, KaskContact, Utc(Dec(13), 9), InteractionKind.Meeting), new CompleteFollowUps(Id(), [Sq12First, sq13], meeting));

        Assert.Single(EventsOf<InteractionLogged>(result));
        Assert.Equal([Sq12First, sq13], EventsOf<FollowUpCompleted>(result).Where(c => c.InteractionId == meeting).Select(c => c.FollowUpId).Order());
    }

    [Fact]
    public void SA60_follow_ups_of_different_targets_cannot_be_completed_together()
    {
        var w = Sa43();
        var call = Id();
        var log = w.Kernel.Log.Count;

        Refused(w.Try(AnnaCtx, Call(call, MariKask, Utc(Dec(13), 10)), new CompleteFollowUps(Id(), [Sq12First, TFirst], call)), "follow-up.different-targets", "followUpIds");

        Assert.Equal(log, w.Kernel.Log.Count);
    }

    public static TheoryData<string, string, string> InvalidCompletes() => new()
    {
        { "already completed", "follow-up.not-open", "followUpIds[0]" },
        { "dismissed", "follow-up.not-open", "followUpIds[0]" },
        { "resolved", "follow-up.not-open", "followUpIds[0]" },
        { "unknown id", "follow-up.not-found", "followUpIds[0]" },
        { "no such interaction", "interaction.not-found", "interactionId" },
        { "a task", "follow-up.interaction-kind-invalid", "interactionId" },
        { "contact Tamm for a K follow-up", "follow-up.interaction-not-of-target", "interactionId" },
        { "a call on 1 Dec", "follow-up.interaction-too-old", "interactionId" },
    };

    [Theory]
    [MemberData(nameof(InvalidCompletes))]
    public void SA61_complete_is_refused_for_closed_or_unknown_follow_ups_and_unfit_interactions(string @case, string code, string field)
    {
        var w = Sa43();
        var call = Id();
        Command[] plan = @case switch
        {
            "already completed" => Completed(w),
            "dismissed" => Dismissed(w),
            "resolved" => Resolved(w),
            "unknown id" => [Call(call, MariKask, Utc(Dec(13), 10)), new CompleteFollowUps(Id(), [Guid.NewGuid()], call)],
            "no such interaction" => [new CompleteFollowUps(Id(), [Sq12First], Guid.NewGuid())],
            "a task" => [Call(call, MariKask, Utc(Dec(13), 10), InteractionKind.Task), new CompleteFollowUps(Id(), [Sq12First], call)],
            "contact Tamm for a K follow-up" => [Call(call, TammContact, Utc(Dec(13), 10)), new CompleteFollowUps(Id(), [Sq12First], call)],
            "a call on 1 Dec" => [Call(call, MariKask, Utc(Dec(1), 10)), new CompleteFollowUps(Id(), [Sq12First], call)],
            _ => throw new ArgumentOutOfRangeException(nameof(@case), @case, null),
        };

        Refused(w.Try(AnnaCtx, plan), code, field);

        Command[] Completed(SaWorld world)
        {
            var first = Id();
            world.Run(Call(first, MariKask, Utc(Dec(13), 10)), AnnaCtx);
            world.Run(new CompleteFollowUps(Id(), [Sq12First], first), AnnaCtx);
            return [Call(call, MariKask, Utc(Dec(13), 11)), new CompleteFollowUps(Id(), [Sq12First], call)];
        }

        Command[] Dismissed(SaWorld world)
        {
            world.Run(new DismissFollowUp(Id(), Sq12First, DismissReason.AlreadyHandled), AnnaCtx);
            return [Call(call, MariKask, Utc(Dec(13), 10)), new CompleteFollowUps(Id(), [Sq12First], call)];
        }

        Command[] Resolved(SaWorld world)
        {
            world.At(Dec(14));
            world.Run(new AcceptSalesQuote(Id(), Sq12, Dec(14)));
            world.RecordDay(Dec(14));
            return [Call(call, MariKask, Utc(Dec(14), 10)), new CompleteFollowUps(Id(), [Sq12First], call)];
        }
    }

    [Fact]
    public void Decision_15_an_interaction_committed_earlier_or_on_the_opening_day_in_the_companys_zone_completes()
    {
        // A call logged earlier (its own plan) on 13 Dec 00:30 Tallinn time (12 Dec 22:30 UTC) is on the opening day.
        var w = Sa43();
        var call = w.Interaction(InteractionKind.Call, Utc(Dec(12), 22, 30), MariKask, context: AnnaCtx);

        var result = w.Try(AnnaCtx, new CompleteFollowUps(Id(), [Sq12First], call));

        Assert.True(result.Committed, Json(result.Errors.Select(e => new { e.Code, e.Field })));
    }

    [Fact]
    public void SA62_a_call_logged_on_the_prospects_opportunity_only_is_with_the_target()
    {
        var w = SaWorld.Create();
        w.O2();
        w.RecordDay(Dec(13));
        var o2 = FollowUpId(KeyId(TargetKind.Contact, UusEhitus, FollowUpKind.OpportunityIdle, O2.ToString("D")), 1);
        Assert.Equal(o2, w.OpenId(UusEhitus, FollowUpKind.OpportunityIdle));
        var call = Id();

        var result = w.Try(MartCtx, Call(call, null, Utc(Dec(13), 10), opportunity: O2, subject: "Asked about the move"), new CompleteFollowUps(Id(), [o2], call));

        Assert.True(result.Committed, Json(result.Errors.Select(e => new { e.Code, e.Field })));
        Assert.Equal(FollowUpStatus.Completed, w.FollowUp(o2).Status);
    }

    // ---- whose follow-up ---------------------------------------------------------------------------------------------

    [Fact]
    public void SA63_Mart_without_crm_manage_may_not_act_on_Annas_follow_up_and_Juhan_may()
    {
        var w = Sa43();
        var call = Id();

        Refused(w.Try(MartCtx, Call(call, MariKask, Utc(Dec(13), 10)), new CompleteFollowUps(Id(), [Sq12First], call)), "follow-up.not-yours", "followUpIds[0]");
        Refused(w.Try(MartCtx, new SnoozeFollowUps(Id(), [Sq12First], Dec(20))), "follow-up.not-yours", "followUpIds[0]");
        Refused(w.Try(MartCtx, new DismissFollowUp(Id(), Sq12First, DismissReason.Other)), "follow-up.not-yours", "followUpId");
        w.Run(new DismissFollowUp(Id(), TFirst, DismissReason.Other), AnnaCtx);
        Refused(w.Try(MartCtx, new ReopenFollowUp(Id(), TFirst)), "follow-up.not-yours", "followUpId");

        Assert.True(w.Try(JuhanCtx, new ReopenFollowUp(Id(), TFirst)).Committed);
        Assert.True(w.Try(JuhanCtx, new SnoozeFollowUps(Id(), [Sq12First], Dec(20))).Committed);
    }

    [Fact]
    public void Decision_4_feedback_on_an_unassigned_follow_up_needs_crm_manage_and_an_in_process_caller_without_scopes_is_trusted()
    {
        var w = SaWorld.Create();
        foreach (var date in new[] { Oct(8), Oct(17), Oct(26), Nov(4) })
        {
            w.Order(L, date);
        }

        w.RecordDay(Dec(13));
        var lRhythm = FollowUpId(KeyId(L, FollowUpKind.OrderRhythm), 1);
        Assert.Null(w.FollowUp(lRhythm).OwnerId);

        Refused(w.Try(AnnaCtx, new SnoozeFollowUps(Id(), [lRhythm], Dec(20))), "follow-up.not-yours", "followUpIds[0]");
        Assert.True(w.Try(TestContexts.Default with { Scopes = null }, new SnoozeFollowUps(Id(), [lRhythm], Dec(20))).Committed);
    }

    // ---- snooze ------------------------------------------------------------------------------------------------------

    [Fact]
    public void SA64_a_snooze_until_16_Dec_takes_the_row_off_Annas_list_until_then()
    {
        var w = Sa43();

        var result = w.Try(AnnaCtx, new SnoozeFollowUps(Id(), [Sq12First], Dec(16)));

        Assert.Equal(Json(new FollowUpSnoozed(Sq12First, Dec(16))), Json(Assert.Single(EventsOf<FollowUpSnoozed>(result))));
        Assert.Equal((FollowUpStatus.Open, (DateOnly?)Dec(16)), w.FollowUp(Sq12First) is var s ? (s.Status, s.SnoozedUntil) : default);
        Assert.DoesNotContain(w.List(Anna, false, Dec(13)), r => r.Id == Sq12First);
        Assert.DoesNotContain(w.List(Anna, false, Dec(15)), r => r.Id == Sq12First);
        Assert.Contains(w.List(Anna, false, Dec(16)), r => r.Id == Sq12First);
    }

    [Fact]
    public void SA65_a_snooze_must_be_after_on_and_at_most_365_days_after_it()
    {
        var w = Sa43();

        Refused(w.Try(AnnaCtx, new SnoozeFollowUps(Id(), [Sq12First], Dec(13))), "follow-up.snooze-not-in-future", "until");
        Refused(w.Try(AnnaCtx, new SnoozeFollowUps(Id(), [Sq12First], Day(2027, 12, 14))), "follow-up.snooze-too-long", "until");
        Assert.True(w.Try(AnnaCtx, new SnoozeFollowUps(Id(), [Sq12First], Day(2027, 12, 13))).Committed);
    }

    [Fact]
    public void Decision_19_On_is_the_kernels_UTC_date_whatever_the_caller_sends()
    {
        var w = Sa43();
        w.Clock.Now = Utc(Dec(13), 23, 0); // 14 Dec 01:00 in Tallinn; the clock date is still 13 Dec.

        // A caller's On of 10 Dec is replaced by 13 Dec, so 13 Dec is not in the future; 14 Dec is, though Tallinn is there already.
        Refused(w.Try(AnnaCtx, new SnoozeFollowUps(Id(), [Sq12First], Dec(13), On: Dec(10))), "follow-up.snooze-not-in-future", "until");
        Assert.True(w.Try(AnnaCtx, new SnoozeFollowUps(Id(), [Sq12First], Dec(14), On: Dec(10))).Committed);
    }

    // ---- not relevant ------------------------------------------------------------------------------------------------

    [Fact]
    public void SA66_not_relevant_stores_the_reason_code_and_the_free_text_stays_in_the_provenance()
    {
        var w = Sa43();
        var command = new DismissFollowUp(Id(), TFirst, DismissReason.Seasonal);

        var result = w.Try(AnnaCtx with { Provenance = new Provenance("Buys in spring") }, command);

        Assert.Equal(Json(new FollowUpDismissed(TFirst, Dec(13), DismissReason.Seasonal)), Json(Assert.Single(EventsOf<FollowUpDismissed>(result))));
        Assert.Equal(
            (FollowUpStatus.Dismissed, (FollowUpCloseReason?)FollowUpCloseReason.NotRelevant, (DismissReason?)DismissReason.Seasonal, (DateOnly?)Dec(13)),
            w.FollowUp(TFirst) is var s ? (s.Status, s.CloseReason, s.DismissReason, s.ClosedOn) : default);
        Assert.Equal([new DismissalEntry(TFirst, null, null, Dec(13))], w.State<FollowUpFeedbackState>(FeedbackStream(T, FollowUpKind.OrderRhythm))!.Dismissals);
        Assert.Equal(new FollowUpKeyState(null, TFirst, 1, null, Dec(13)), w.State<FollowUpKeyState>(KeyStream(TKey)));
        Assert.DoesNotContain("Buys in spring", OwnData(w), StringComparison.Ordinal);
        Assert.Equal("Buys in spring", Assert.Single(w.Kernel.Audit, a => a.CommandId == command.CommandId).Provenance.Reason);
    }

    [Fact]
    public void SA67_reopen_undoes_not_relevant_in_the_feedback_and_key_records()
    {
        var w = Sa43();
        w.Run(new DismissFollowUp(Id(), TFirst, DismissReason.Seasonal), AnnaCtx);

        var result = w.Try(AnnaCtx, new ReopenFollowUp(Id(), TFirst));

        Assert.Equal(Json(new FollowUpReopened(TFirst)), Json(Assert.Single(EventsOf<FollowUpReopened>(result))));
        var state = w.FollowUp(TFirst);
        Assert.Equal((FollowUpStatus.Open, (DateOnly?)null, (DateOnly?)null, (FollowUpCloseReason?)null, (DismissReason?)null), (state.Status, state.SnoozedUntil, state.ClosedOn, state.CloseReason, state.DismissReason));
        Assert.Empty(w.State<FollowUpFeedbackState>(FeedbackStream(T, FollowUpKind.OrderRhythm))!.Dismissals);
        Assert.Equal(new FollowUpKeyState(TFirst, TFirst, 1, null, null), w.State<FollowUpKeyState>(KeyStream(TKey)));
        Assert.Contains(new OpenEntry(TKey, TFirst), w.State<OpenFollowUpsState>(OpenStream(Bucket(TKey)))!.Open);
    }

    [Fact]
    public void SA68_reopen_after_done_clears_lastDoneOn_and_the_call_stays_in_CRM()
    {
        var w = Sa43();
        var i1 = Id();
        w.Try(AnnaCtx, Call(i1, MariKask, Utc(Dec(13), 10)), new CompleteFollowUps(Id(), [Sq12First], i1));

        w.Try(AnnaCtx, new ReopenFollowUp(Id(), Sq12First));

        var state = w.FollowUp(Sq12First);
        Assert.Equal((FollowUpStatus.Open, (Guid?)null), (state.Status, state.InteractionId));
        Assert.Equal(new FollowUpKeyState(Sq12First, Sq12First, 1, null, null), w.State<FollowUpKeyState>(KeyStream(Sq12Key)));
        Assert.Contains(Log<InteractionLogged>(w.Kernel), e => e.InteractionId == i1);
        Assert.DoesNotContain(w.Kernel.Log, e => e.Event.GetType().Name.Contains("InteractionDeleted", StringComparison.Ordinal));
    }

    [Fact]
    public void SA69_reopen_clears_a_snooze_and_is_refused_on_an_open_follow_up_not_snoozed()
    {
        var w = Sa43();
        w.Run(new SnoozeFollowUps(Id(), [Sq12First], Dec(16)), AnnaCtx);

        w.Try(AnnaCtx, new ReopenFollowUp(Id(), Sq12First));

        Assert.Equal((FollowUpStatus.Open, (DateOnly?)null), w.FollowUp(Sq12First) is var s ? (s.Status, s.SnoozedUntil) : default);
        Refused(w.Try(AnnaCtx, new ReopenFollowUp(Id(), Sq12First)), "follow-up.not-closed", "followUpId");
    }

    [Fact]
    public void SA70_a_resolved_follow_up_cannot_be_reopened()
    {
        var w = Sa43();
        w.At(Dec(14));
        w.Order(T, Dec(14));
        w.RecordDay(Dec(14));

        Refused(w.Try(AnnaCtx, new ReopenFollowUp(Id(), TFirst)), "follow-up.resolved-not-reopenable", "followUpId");
    }

    [Fact]
    public void SA71_only_the_keys_newest_follow_up_can_be_reopened()
    {
        var w = Sa43();
        w.Run(new DismissFollowUp(Id(), TFirst, DismissReason.Seasonal), AnnaCtx);
        w.Run(new SetFollowUpSettings(Id(), Defaults() with { DismissDays = 0 }), EvaCtx);
        var record = w.RecordDay(Dec(14));
        var second = FollowUpId(TKey, 2);
        var opened = Assert.Single(EventsOf<FollowUpOpened>(record));
        Assert.Equal((second, 52 >> 1), (opened.FollowUpId, opened.Score));
        w.Run(new DismissFollowUp(Id(), second, DismissReason.NotInterested), AnnaCtx);

        Refused(w.Try(AnnaCtx, new ReopenFollowUp(Id(), TFirst)), "follow-up.superseded", "followUpId");

        Assert.Equal(2, w.State<FollowUpFeedbackState>(FeedbackStream(T, FollowUpKind.OrderRhythm))!.Dismissals.Count);
    }

    // ---- mutes on the kernel (section 4) -----------------------------------------------------------------------------

    [Fact]
    public void SA39_done_on_14_Dec_mutes_SQ_12_until_28_Dec_then_a_new_follow_up_opens()
    {
        var w = Sa43();
        w.At(Dec(14));
        var call = Id();
        w.Try(AnnaCtx, Call(call, MariKask, Utc(Dec(14), 10)), new CompleteFollowUps(Id(), [Sq12First], call));

        Assert.DoesNotContain(w.Preview(Dec(20)).Signals, s => s.Signal.SubjectId == Sq12);
        Assert.DoesNotContain(w.Preview(Dec(21)).Signals, s => s.Signal.SubjectId == Sq12);
        var day28 = w.Preview(Dec(28)).Signals.Where(s => s.Signal.SubjectId == Sq12).ToArray();
        Assert.Equal(
            [$"{Name(FollowUpKind.QuoteExpiring)} 60 {Name(FollowUpPreviewAction.Open)}", $"{Name(FollowUpKind.QuoteFollowUp)} 57 {Name(FollowUpPreviewAction.Open)}"],
            day28.Select(s => $"{Name(s.Signal.Kind)} {s.Signal.Score} {Name(s.Action)}").Order(StringComparer.Ordinal));

        var record = w.RecordDay(Dec(28));

        var reopenedKey = Assert.Single(EventsOf<FollowUpOpened>(record), o => o.KeyId == Sq12Key);
        Assert.Equal(FollowUpId(Sq12Key, 2), reopenedKey.FollowUpId);
        Assert.NotEqual(Sq12First, reopenedKey.FollowUpId);
    }

    [Fact]
    public void SA40_a_dismissed_rhythm_is_muted_until_13_Mar_2027_and_returns_halved()
    {
        var w = SaWorld.Create();
        w.TOrders();
        w.RecordDay(Dec(13));
        w.Run(new DismissFollowUp(Id(), TFirst, DismissReason.NotInterested), AnnaCtx);

        Assert.Empty(w.Signals(Dec(14), T, FollowUpKind.OrderRhythm));
        Assert.Empty(w.Signals(Day(2027, 3, 12), T, FollowUpKind.OrderRhythm));
        Assert.Equal(37, Assert.Single(w.Signals(Day(2027, 3, 13), T, FollowUpKind.OrderRhythm)).Score);
    }

    [Fact]
    public void SA41_three_dismissals_in_the_year_mute_the_kind_until_the_first_leaves_the_window()
    {
        var w = SaWorld.Create();
        w.TOrders();
        w.RecordDay(Dec(13));
        w.Run(new DismissFollowUp(Id(), TFirst, DismissReason.NotInterested), AnnaCtx);
        w.RecordDay(Day(2027, 3, 13));
        w.Run(new DismissFollowUp(Id(), FollowUpId(TKey, 2), DismissReason.NotInterested), AnnaCtx);
        var june = w.RecordDay(Day(2027, 6, 11));
        Assert.Equal((FollowUpId(TKey, 3), (45 + 30) >> 2), Assert.Single(EventsOf<FollowUpOpened>(june)) is var o ? (o.FollowUpId, o.Score) : default);
        w.Run(new DismissFollowUp(Id(), FollowUpId(TKey, 3), DismissReason.NotInterested), AnnaCtx);
        w.At(Day(2027, 11, 1));
        w.Order(T, Day(2027, 11, 1));

        foreach (var day in new[] { Day(2027, 6, 11), Day(2027, 9, 10), Day(2027, 12, 1), Day(2027, 12, 12) })
        {
            Assert.Empty(w.Signals(day, T, FollowUpKind.OrderRhythm));
        }

        var signal = Assert.Single(w.Signals(Day(2027, 12, 13), T, FollowUpKind.OrderRhythm));
        Assert.Equal((17, Day(2027, 11, 1), 9), (signal.Score, signal.Facts.LastOrderOn!.Value, signal.Facts.UsualIntervalDays!.Value));
    }

    [Fact]
    public void SA42_reopening_the_dismissed_follow_up_lifts_its_mute_and_halving()
    {
        var w = SaWorld.Create();
        w.TOrders();
        w.RecordDay(Dec(13));
        w.Run(new DismissFollowUp(Id(), TFirst, DismissReason.NotInterested), AnnaCtx);
        w.At(Dec(14));

        w.Try(AnnaCtx, new ReopenFollowUp(Id(), TFirst));

        Assert.Equal(FollowUpStatus.Open, w.FollowUp(TFirst).Status);
        var preview = Assert.Single(w.Preview(Dec(14)).Signals, s => s.Signal.Kind == FollowUpKind.OrderRhythm);
        Assert.Equal((52, FollowUpPreviewAction.Refresh, (Guid?)TFirst), (preview.Signal.Score, preview.Action, preview.FollowUpId));
    }

    [Fact]
    public void Decision_13_feedback_entries_older_than_365_days_are_dropped_on_the_next_write()
    {
        var w = SaWorld.Create();
        w.TOrders();
        w.RecordDay(Dec(13));
        w.Run(new DismissFollowUp(Id(), TFirst, DismissReason.NotInterested), AnnaCtx);
        w.RecordDay(Day(2027, 3, 13));
        w.At(Day(2027, 12, 13));
        w.Order(T, Day(2027, 11, 1));
        w.RecordDay(Day(2027, 12, 13));
        var latest = w.State<FollowUpKeyState>(KeyStream(TKey))!;
        Assert.NotNull(latest.OpenId);

        w.Run(new DismissFollowUp(Id(), latest.OpenId!.Value, DismissReason.Other), AnnaCtx);

        Assert.Equal([Day(2027, 12, 13)], w.State<FollowUpFeedbackState>(FeedbackStream(T, FollowUpKind.OrderRhythm))!.Dismissals.Select(d => d.DismissedOn));
    }
}
