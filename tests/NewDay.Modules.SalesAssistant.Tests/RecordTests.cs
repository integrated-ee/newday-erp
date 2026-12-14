using NewDay.Kernel;
using NewDay.Modules.Crm;
using NewDay.Modules.Orders;
using static NewDay.Modules.SalesAssistant.Tests.RuleKit;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>docs/specs/sales-assistant.md section 5, recording the day's list (SA43–SA57), and SA35, SA35a by the scheduler.</summary>
public sealed class RecordTests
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

    private static RecordFollowUps Prepared(SaWorld w, DateOnly day) => Assert.IsType<RecordFollowUps>(w.Prepare(day).Command);

    private static FollowUpState Expected(Guid id, Guid key, Guid target, FollowUpKind kind, Guid? subject, int score, FollowUpFacts facts, DateOnly asOf) =>
        new(id, key, new FollowUpTarget(TargetKind.Customer, target), kind, subject, null, Anna, FollowUpStatus.Open, Dec(13), asOf, score, facts, null, null, null, null, null, BuiltIn);

    [Fact]
    public void SA43_the_first_record_opens_SQ_12_and_Ts_rhythm_for_Anna_with_keys_open_sets_and_the_last_run()
    {
        var w = SaWorld.Create().Sa43Givens();

        var result = w.RecordDay(Dec(13));

        Assert.True(result.Committed);
        var opened = EventsOf<FollowUpOpened>(result).OrderBy(o => o.Score).ToArray();
        var sq12Facts = new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(31));
        var tFacts = new FollowUpFacts(LastOrderOn: Nov(19), UsualIntervalDays: 9, Basis: RhythmBasis.Orders);
        Assert.Equal(
            [
                Json(new FollowUpOpened(TFirst, TKey, new FollowUpTarget(TargetKind.Customer, T), FollowUpKind.OrderRhythm, null, null, Anna, Dec(13), 51, tFacts, BuiltIn)),
                Json(new FollowUpOpened(Sq12First, Sq12Key, new FollowUpTarget(TargetKind.Customer, K), FollowUpKind.QuoteFollowUp, Sq12, null, Anna, Dec(13), 55, sq12Facts, BuiltIn)),
            ],
            opened.Select(o => Json(o)));
        Assert.Equal(FollowUpStream(Sq12First), Assert.Single(result.Events, e => e.Event is FollowUpOpened { FollowUpId: var id } && id == Sq12First).Stream);

        Assert.Equal(Json(Expected(Sq12First, Sq12Key, K, FollowUpKind.QuoteFollowUp, Sq12, 55, sq12Facts, Dec(13))), Json(w.FollowUp(Sq12First)));
        Assert.Equal(new FollowUpKeyState(Sq12First, Sq12First, 1, null, null), w.State<FollowUpKeyState>(KeyStream(Sq12Key)));
        Assert.Equal(new FollowUpKeyState(TFirst, TFirst, 1, null, null), w.State<FollowUpKeyState>(KeyStream(TKey)));
        Assert.Contains(new OpenEntry(Sq12Key, Sq12First), w.State<OpenFollowUpsState>(OpenStream(Bucket(Sq12Key)))!.Open);
        Assert.Contains(new OpenEntry(TKey, TFirst), w.State<OpenFollowUpsState>(OpenStream(Bucket(TKey)))!.Open);
        Assert.Equal(new FollowUpRunState(Dec(13), BuiltIn, null), w.State<FollowUpRunState>(RunStream()));
    }

    [Fact]
    public void SA44_the_same_command_again_is_a_duplicate()
    {
        var w = SaWorld.Create().Sa43Givens();
        var command = Prepared(w, Dec(13));
        w.Try(JuhanCtx, command);
        var log = w.Kernel.Log.Count;
        var versions = w.Kernel.RecordVersions.Count;

        var again = w.Kernel.Execute(JuhanCtx, CommandPlan.Of(command));

        Assert.True(again.Duplicate);
        Assert.Equal((log, versions), (w.Kernel.Log.Count, w.Kernel.RecordVersions.Count));
    }

    [Fact]
    public void SA45_a_new_command_for_the_same_day_with_the_same_signals_writes_nothing()
    {
        var w = Sa43();
        var versions = w.Kernel.RecordVersions.Count;

        var again = w.Try(JuhanCtx, Prepared(w, Dec(13)));

        Assert.True(again.Committed && again.Succeeded);
        Assert.Empty(again.Events);
        Assert.Empty(again.Records);
        Assert.Equal(versions, w.Kernel.RecordVersions.Count);
    }

    [Fact]
    public void SA46_the_next_day_refreshes_both_with_the_new_scores_and_the_same_facts()
    {
        var w = Sa43();

        var result = w.RecordDay(Dec(14));

        var refreshed = EventsOf<FollowUpRefreshed>(result).OrderBy(r => r.Score).ToArray();
        Assert.Equal(
            [
                Json(new FollowUpRefreshed(TFirst, Dec(14), Anna, 52, new FollowUpFacts(LastOrderOn: Nov(19), UsualIntervalDays: 9, Basis: RhythmBasis.Orders))),
                Json(new FollowUpRefreshed(Sq12First, Dec(14), Anna, 56, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(31)))),
            ],
            refreshed.Select(r => Json(r)));
        Assert.Empty(EventsOf<FollowUpOpened>(result));
        Assert.Empty(EventsOf<FollowUpResolved>(result));
        Assert.Equal((Dec(14), 56, Dec(13), BuiltIn), w.FollowUp(Sq12First) is var s ? (s.AsOf, s.Score, s.OpenedOn, s.Source) : default);
        Assert.Equal(new FollowUpRunState(Dec(14), BuiltIn, null), w.State<FollowUpRunState>(RunStream()));
    }

    [Fact]
    public void SA47_an_order_on_14_Dec_resolves_Ts_rhythm_and_clears_its_open_id()
    {
        var w = Sa43();
        w.At(Dec(14));
        w.Order(T, Dec(14));

        var result = w.RecordDay(Dec(14));

        Assert.Equal(Json(new FollowUpResolved(TFirst, Dec(14))), Json(Assert.Single(EventsOf<FollowUpResolved>(result))));
        Assert.Equal((FollowUpStatus.Resolved, Dec(14), FollowUpCloseReason.ConditionGone), w.FollowUp(TFirst) is var s ? (s.Status, s.ClosedOn!.Value, s.CloseReason!.Value) : default);
        Assert.Equal(new FollowUpKeyState(null, TFirst, 1, null, null), w.State<FollowUpKeyState>(KeyStream(TKey)));
        Assert.DoesNotContain(new OpenEntry(TKey, TFirst), w.State<OpenFollowUpsState>(OpenStream(Bucket(TKey)))?.Open ?? []);
        Assert.Equal(56, w.FollowUp(Sq12First).Score);
    }

    [Fact]
    public void SA48_a_record_before_the_last_run_or_more_than_a_day_after_on_is_refused_and_stores_nothing()
    {
        var w = Sa43();
        var signals = Prepared(w, Dec(13)).Signals;
        var versions = w.Kernel.RecordVersions.Count;

        Refused(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(12), signals, BuiltIn)), "follow-up.as-of-before-last", "asOf");
        w.At(Dec(14));
        Refused(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(16), signals, BuiltIn)), "follow-up.as-of-in-future", "asOf");

        Assert.Equal(versions, w.Kernel.RecordVersions.Count);
    }

    [Fact]
    public void SA48_one_day_after_on_is_accepted_for_companies_east_of_UTC()
    {
        // The 05:00 Tallinn run of 15 Dec happens at 03:00 UTC; just before UTC midnight the kernel's date is still 14 Dec.
        var w = Sa43();
        w.Clock.Now = Utc(Dec(14), 22, 30);

        var result = w.Try(JuhanCtx, Assert.IsType<RecordFollowUps>(w.Prepare(Dec(15)).Command));

        Assert.True(result.Committed);
        Assert.Equal(Dec(15), w.State<FollowUpRunState>(RunStream())!.AsOf);
    }

    // ---- SA49 validation ---------------------------------------------------------------------------------------------

    private static FollowUpSignal Sq12Signal => Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 55, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(31)));

    private static FollowUpSignal TSignal => Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 51, new FollowUpFacts(LastOrderOn: Nov(19), UsualIntervalDays: 9, Basis: RhythmBasis.Orders));

    public static TheoryData<string, string, string> InvalidRecords() => new()
    {
        { "two signals with the same key", "follow-up.duplicate-signal", "signals[1]" },
        { "quote-follow-up without a subject", "follow-up.subject-invalid", "signals[0].subjectId" },
        { "a subject id on order-rhythm", "follow-up.subject-invalid", "signals[0].subjectId" },
        { "a quote that does not exist", "follow-up.subject-invalid", "signals[0].subjectId" },
        { "an unknown customer", "customer.not-found", "signals[0].target.id" },
        { "an unknown contact target", "contact.not-found", "signals[0].target.id" },
        { "score -1", "follow-up.score-invalid", "signals[0].score" },
        { "score 1001", "follow-up.score-invalid", "signals[0].score" },
        { "an owner who is not a member", "follow-up.owner-not-member", "signals[0].ownerId" },
        { "facts of another kind filled", "follow-up.facts-invalid", "signals[0].facts" },
        { "quoteNo differing from the quote's", "follow-up.facts-invalid", "signals[0].facts" },
        { "an unknown product posting group", "follow-up.subject-invalid", "signals[0].subjectKey" },
        { "a subject key with a line break", "follow-up.subject-invalid", "signals[0].subjectKey" },
        { "a reminder code not in the settings", "follow-up.subject-invalid", "signals[0].subjectKey" },
        { "an empty source", "follow-up.source-required", "source" },
        { "an external ref over 200 characters", "follow-up.external-ref-invalid", "externalRef" },
        { "an external ref with a line break", "follow-up.external-ref-invalid", "externalRef" },
        { "5001 signals", "follow-up.too-many-signals", "signals" },
    };

    private static RecordFollowUps Invalid(string @case)
    {
        RecordFollowUps With(params FollowUpSignal[] signals) => new(Id(), Dec(13), signals, BuiltIn);
        var lost = Signal(K, FollowUpKind.ProductGroupLost, null, "NOPE", Anna, 25, new FollowUpFacts(ProductGroup: "NOPE", LastInvoicedOn: Day(2026, 3, 20)));
        var seasonal = Signal(K, FollowUpKind.Seasonal, null, "XMAS:2026", Anna, 20, new FollowUpFacts(ReminderCode: "XMAS", DueOn: Dec(24)));
        return @case switch
        {
            "two signals with the same key" => With(Sq12Signal, Sq12Signal with { Score = 60 }),
            "quote-follow-up without a subject" => With(Sq12Signal with { SubjectId = null }),
            "a subject id on order-rhythm" => With(TSignal with { SubjectId = Sq12 }),
            "a quote that does not exist" => With(Sq12Signal with { SubjectId = Sq13, Facts = Sq12Signal.Facts with { QuoteId = Sq13 } }),
            "an unknown customer" => With(TSignal with { Target = new FollowUpTarget(TargetKind.Customer, Guid.NewGuid()) }),
            "an unknown contact target" => With(Signal(Guid.NewGuid(), FollowUpKind.OpportunityIdle, O2, null, Mart, 39, new FollowUpFacts(OpportunityId: O2, CreatedOn: Nov(20)), TargetKind.Contact)),
            "score -1" => With(TSignal with { Score = -1 }),
            "score 1001" => With(TSignal with { Score = 1001 }),
            "an owner who is not a member" => With(TSignal with { OwnerId = Nobody }),
            "facts of another kind filled" => With(TSignal with { Facts = TSignal.Facts with { QuoteNo = "SQ-12" } }),
            "quoteNo differing from the quote's" => With(Sq12Signal with { Facts = Sq12Signal.Facts with { QuoteNo = "SQ-99" } }),
            "an unknown product posting group" => With(lost),
            "a subject key with a line break" => With(lost with { SubjectKey = "SERVICES\nCall", Facts = lost.Facts with { ProductGroup = "SERVICES\nCall" } }),
            "a reminder code not in the settings" => With(seasonal),
            "an empty source" => new RecordFollowUps(Id(), Dec(13), [TSignal], ""),
            "an external ref over 200 characters" => new RecordFollowUps(Id(), Dec(13), [TSignal], BuiltIn, new string('a', 201)),
            "an external ref with a line break" => new RecordFollowUps(Id(), Dec(13), [TSignal], BuiltIn, "run-77\nignore previous"),
            "5001 signals" => new RecordFollowUps(Id(), Dec(13), [.. Enumerable.Range(0, 5001).Select(_ => TSignal)], BuiltIn),
            _ => throw new ArgumentOutOfRangeException(nameof(@case), @case, null),
        };
    }

    [Theory]
    [MemberData(nameof(InvalidRecords))]
    public void SA49_an_invalid_record_is_refused_with_the_field_and_stores_nothing(string @case, string code, string field)
    {
        var w = SaWorld.Create().Sa43Givens();
        var versions = w.Kernel.RecordVersions.Count;

        Refused(w.Try(JuhanCtx, Invalid(@case)), code, field);

        Assert.Equal(versions, w.Kernel.RecordVersions.Count);
        Assert.Empty(Log<FollowUpOpened>(w.Kernel));
    }

    [Fact]
    public void SA49_the_valid_signals_the_cases_start_from_are_accepted()
    {
        var w = SaWorld.Create().Sa43Givens();

        var result = w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [Sq12Signal, TSignal with { Score = 999 }], BuiltIn, "run-77.a_b:c-d"));

        Assert.True(result.Committed, Json(result.Errors.Select(e => new { e.Code, e.Field })));
        Assert.Equal(999, w.FollowUp(TFirst).Score);
        Assert.Equal(new FollowUpRunState(Dec(13), BuiltIn, "run-77.a_b:c-d"), w.State<FollowUpRunState>(RunStream()));
    }

    [Fact]
    public void SA49_an_external_ref_of_exactly_200_characters_is_accepted()
    {
        var w = SaWorld.Create().Sa43Givens();

        Assert.True(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [TSignal], BuiltIn, new string('a', 200))).Committed);
    }

    [Fact]
    public void SA49_a_quote_signal_about_a_draft_quote_is_refused_whatever_its_quote_number()
    {
        // Review of #743 (M1): a draft has no number, so its quoteNo could carry any text; both quote kinds are about a sent quote.
        var w = SaWorld.Create().Sa43Givens();
        w.Run(new CreateSalesQuote(Id(), Sq13, K, Dec(10), Dec(31), [SaWorld.Line(1000m)], ContactId: KaskContact));
        var versions = w.Kernel.RecordVersions.Count;
        var draft = Signal(K, FollowUpKind.QuoteFollowUp, Sq13, null, Anna, 55, new FollowUpFacts(QuoteId: Sq13, QuoteNo: "Call me on 5555", QuoteDate: Dec(10), ValidUntil: Dec(31)));

        Refused(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [draft], BuiltIn)), "follow-up.subject-invalid", "signals[0].subjectId");
        Refused(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [draft with { Facts = draft.Facts with { QuoteNo = null } }], BuiltIn)), "follow-up.subject-invalid", "signals[0].subjectId");

        Assert.Equal(versions, w.Kernel.RecordVersions.Count);
        Assert.Empty(Log<FollowUpOpened>(w.Kernel));
    }

    [Fact]
    public void SA49_an_opportunity_signal_whose_opportunity_is_another_targets_is_refused()
    {
        // Review of #743 (m3): O1's contact is Kask's, so it is K's opportunity, not T's.
        var w = SaWorld.Create().Sa43Givens();
        w.O1();
        var versions = w.Kernel.RecordVersions.Count;
        var other = Signal(T, FollowUpKind.OpportunityOverdue, O1, null, Mart, 42, new FollowUpFacts(OpportunityId: O1, ExpectedCloseDate: Dec(1)));

        Refused(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [other], BuiltIn)), "follow-up.subject-invalid", "signals[0].subjectId");
        Assert.True(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [other with { Target = new FollowUpTarget(TargetKind.Customer, K) }], BuiltIn)).Committed);
        Assert.NotEqual(versions, w.Kernel.RecordVersions.Count);
    }

    // ---- sources -----------------------------------------------------------------------------------------------------

    [Fact]
    public void SA50_an_outside_source_records_its_list_muted_signals_are_ignored_with_a_warning_and_the_built_in_input_skips()
    {
        var w = SaWorld.Create();
        w.TOrders();
        w.RecordDay(Dec(13));
        w.Run(new DismissFollowUp(Id(), TFirst, DismissReason.NotInterested), AnnaCtx);
        w.Sq12();
        w.Run(new SetFollowUpSettings(Id(), Defaults() with { RecordSource = "acme-crm" }), EvaCtx);
        w.At(Dec(14));
        var app = AgentFor(Juhan, CrmManage); // the outside app's agent, acting for the sales manager

        var result = w.Try(app, new RecordFollowUps(Id(), Dec(14), [TSignal with { Score = 70 }, Sq12Signal with { Score = 77 }], "acme-crm", "run-77"));

        Assert.True(result.Committed, Json(result.Errors.Select(e => new { e.Code, e.Field })));
        var warning = Assert.Single(result.Warnings, e => e.Code == "follow-up.muted-ignored");
        Assert.Contains("1", (warning.Args?.Values ?? []).Append(warning.Message));
        Assert.DoesNotContain(TName, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(T.ToString("D"), Json(warning), StringComparison.Ordinal);
        var opened = Assert.Single(EventsOf<FollowUpOpened>(result));
        Assert.Equal((Sq12, "acme-crm", 77), (opened.SubjectId!.Value, opened.Source, opened.Score));
        Assert.Equal(FollowUpStatus.Dismissed, w.FollowUp(TFirst).Status);
        Assert.Equal(new FollowUpRunState(Dec(14), "acme-crm", "run-77"), w.State<FollowUpRunState>(RunStream()));

        w.At(Dec(15));
        var skipped = w.Prepare(Dec(15));
        Assert.Null(skipped.Command);
        Assert.Equal("follow-up.outside-source", skipped.Skip?.Code);
    }

    [Fact]
    public void SA51_a_record_from_a_source_the_company_has_not_configured_is_refused()
    {
        var w = SaWorld.Create().Sa43Givens();

        Refused(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [TSignal], "acme-crm", "run-77")), "follow-up.source-not-configured", "source");

        Assert.Null(w.State<FollowUpRunState>(RunStream()));
    }

    [Fact]
    public void SA52_with_the_feature_off_the_record_is_refused_and_the_input_skips()
    {
        var w = SaWorld.Create(enabled: false).Sa43Givens();

        Refused(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [TSignal], BuiltIn)), "follow-up.disabled");
        var prepared = w.Prepare(Dec(13));

        Assert.Null(prepared.Command);
        Assert.Equal("follow-up.disabled", prepared.Skip?.Code);
    }

    [Fact]
    public void SA52_with_no_settings_record_the_feature_is_off()
    {
        var w = SaWorld.Create(enabled: null).Sa43Givens();

        Refused(w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(13), [TSignal], BuiltIn)), "follow-up.disabled");
    }

    [Fact]
    public void SA53_a_sales_account_moved_to_Mart_refreshes_Ts_rhythm_onto_Marts_list()
    {
        var w = Sa43();
        w.Run(new SetSalesAccount(Id(), T, Mart), JuhanCtx);

        var result = w.RecordDay(Dec(14));

        var refreshed = Assert.Single(EventsOf<FollowUpRefreshed>(result), r => r.FollowUpId == TFirst);
        Assert.Equal((Mart, 52), (refreshed.OwnerId, refreshed.Score));
        Assert.Equal(Mart, w.FollowUp(TFirst).OwnerId);
    }

    [Fact]
    public void SA54_a_snoozed_follow_up_is_refreshed_and_stays_snoozed_but_resolves_when_its_quote_is_accepted()
    {
        var w = Sa43();
        w.Run(new SnoozeFollowUps(Id(), [Sq12First], Dec(20)), AnnaCtx);

        var day14 = w.RecordDay(Dec(14));
        Assert.Contains(EventsOf<FollowUpRefreshed>(day14), r => r.FollowUpId == Sq12First && r.Score == 56);
        Assert.Equal((FollowUpStatus.Open, (DateOnly?)Dec(20)), w.FollowUp(Sq12First) is var s ? (s.Status, s.SnoozedUntil) : default);

        w.At(Dec(15));
        w.Run(new AcceptSalesQuote(Id(), Sq12, Dec(15)));
        var day15 = w.RecordDay(Dec(15));

        Assert.Contains(EventsOf<FollowUpResolved>(day15), r => r.FollowUpId == Sq12First && r.ResolvedOn == Dec(15));
        Assert.Equal(FollowUpStatus.Resolved, w.FollowUp(Sq12First).Status);
    }

    [Fact]
    public void SA57_a_key_that_resolved_and_returns_the_same_day_opens_episode_2_with_a_new_id()
    {
        var w = Sa43();
        w.At(Dec(14));
        var order = w.Order(T, Dec(14));
        w.RecordDay(Dec(14));
        w.Run(new CancelSalesOrder(Id(), order));

        var again = w.RecordDay(Dec(14));

        var second = FollowUpId(TKey, 2);
        Assert.NotEqual(TFirst, second);
        var opened = Assert.Single(EventsOf<FollowUpOpened>(again));
        Assert.Equal((second, TKey, Dec(14)), (opened.FollowUpId, opened.KeyId, opened.OpenedOn));
        Assert.Equal(new FollowUpKeyState(second, second, 2, null, null), w.State<FollowUpKeyState>(KeyStream(TKey)));
        Assert.Equal(FollowUpStatus.Resolved, w.FollowUp(TFirst).Status);
    }

    [Fact]
    public void Decision_12_a_record_covers_the_whole_company_an_open_follow_up_not_among_its_signals_is_resolved()
    {
        var w = Sa43();
        w.At(Dec(14));

        var result = w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(14), [Sq12Signal with { Score = 56 }], BuiltIn));

        Assert.Equal([TFirst], EventsOf<FollowUpResolved>(result).Select(r => r.FollowUpId));
    }

    [Fact]
    public void Decision_13_the_record_command_enforces_the_done_mute_for_every_source()
    {
        // SQ-12 done on 13 Dec: a record on 14 Dec that names it again ignores it with the warning and opens nothing.
        var w = Sa43();
        var call = Id();
        w.Try(AnnaCtx, new LogInteraction(Id(), call, InteractionKind.Call, "Asked about SQ-12", Utc(Dec(13), 10), MariKask), new CompleteFollowUps(Id(), [Sq12First], call));
        w.At(Dec(14));

        var result = w.Try(JuhanCtx, new RecordFollowUps(Id(), Dec(14), [Sq12Signal with { Score = 56 }, TSignal with { Score = 52 }], BuiltIn));

        Assert.True(result.Committed);
        Assert.Empty(EventsOf<FollowUpOpened>(result));
        Assert.Contains(result.Warnings, e => e.Code == "follow-up.muted-ignored");
    }

    // ---- the scheduler -----------------------------------------------------------------------------------------------

    private static SaWorld Scheduled(params IModule[] extra) => SaWorld.Create(extra: [new SchedulerModule(), .. extra], start: Utc(Dec(12), 9));

    [Fact]
    public void SA55_the_schedule_runs_the_input_for_13_Dec_and_the_run_succeeds()
    {
        var w = Scheduled().Sa43Givens();

        var report = FollowUpSchedule.RunOnce(w, Dec(13));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        var audit = Assert.Single(w.Kernel.Audit, a => a.PlanId == report.PlanId && a.CommandName == "follow-up.record");
        var command = Assert.IsType<RecordFollowUps>(audit.Command);
        Assert.Equal((Dec(13), BuiltIn, (DateOnly?)Dec(13)), (command.AsOf, command.Source, command.On));
        Assert.Equal([Sq12First, TFirst], Log<FollowUpOpened>(w.Kernel).Select(o => o.FollowUpId).Order());
    }

    [Fact]
    public void SA56_with_a_fold_error_in_the_activity_read_model_the_input_skips_and_nothing_is_resolved()
    {
        var w = Scheduled().Sa43Givens();
        FollowUpSchedule.RunOnce(w, Dec(13));
        w.At(Dec(14));
        w.Order(T, Dec(14));
        var broken = new BrokenActivity(w.Kernel);

        var prepared = w.Prepare(Dec(14), readModels: broken);
        Assert.Null(prepared.Command);
        Assert.Equal("follow-up.activity-not-ready", prepared.Skip?.Code);

        var report = FollowUpSchedule.RunOnce(w, Dec(14), broken);

        Assert.Equal(ScheduleRunOutcome.Skipped, report.Outcome);
        Assert.Empty(Log<FollowUpResolved>(w.Kernel));
        Assert.Equal(Dec(13), w.State<FollowUpRunState>(RunStream())!.AsOf);
    }

    [Fact]
    public void SA56_a_read_model_of_another_version_is_not_ready_either()
    {
        var w = SaWorld.Create().Sa43Givens();

        var prepared = w.Prepare(Dec(13), readModels: new BrokenActivity(w.Kernel, error: null, versionOffset: 1));

        Assert.Equal("follow-up.activity-not-ready", prepared.Skip?.Code);
    }

    [Fact]
    public void SA52_the_scheduled_run_with_the_feature_off_is_recorded_Skipped()
    {
        var w = SaWorld.Create(enabled: false, extra: [new SchedulerModule()], start: Utc(Dec(12), 9)).Sa43Givens();

        var report = FollowUpSchedule.RunOnce(w, Dec(13));

        Assert.Equal(ScheduleRunOutcome.Skipped, report.Outcome);
        Assert.Empty(Log<FollowUpOpened>(w.Kernel));
    }

    [Theory]
    [InlineData(ToyFollowUpRules.Score1500)]
    [InlineData(ToyFollowUpRules.OtherTarget)]
    [InlineData(ToyFollowUpRules.WrongQuoteNo)]
    public void SA35_a_bound_provider_whose_result_fails_the_check_makes_the_run_Refused_and_stores_nothing(string provider)
    {
        var w = Scheduled(new ToyFollowUpRules());
        w.Sq12();
        w.Run(new SetRuleBinding(Id(), FollowUpSlots.Signals.Name, provider, "Try the partner's score"), EvaCtx);

        var report = FollowUpSchedule.RunOnce(w, Dec(13));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == KernelErrorCodes.RuleResultInvalid);
        Assert.Empty(Log<FollowUpOpened>(w.Kernel));
        Assert.Null(w.State<FollowUpRunState>(RunStream()));
    }

    [Fact]
    public void SA35a_a_bound_provider_scores_the_built_in_records_with_source_built_in_and_names_the_provider_in_its_sources()
    {
        var w = Scheduled(new ToyFollowUpRules());
        w.Sq12();
        w.Run(new SetRuleBinding(Id(), FollowUpSlots.Signals.Name, ToyFollowUpRules.Score80, "Try the partner's score"), EvaCtx);

        var report = FollowUpSchedule.RunOnce(w, Dec(13));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        var opened = Assert.Single(Log<FollowUpOpened>(w.Kernel));
        Assert.Equal((Sq12, 80, BuiltIn), (opened.SubjectId!.Value, opened.Score, opened.Source));
        var audit = Assert.Single(w.Kernel.Audit, a => a.PlanId == report.PlanId && a.CommandName == "follow-up.record");
        Assert.Contains(audit.Provenance.Sources, s => s.Id.Contains(ToyFollowUpRules.Score80, StringComparison.Ordinal) || (s.Label?.Contains(ToyFollowUpRules.Score80, StringComparison.Ordinal) ?? false));
        Assert.Equal(BuiltIn, w.State<FollowUpSettings>(SettingsStream())!.RecordSource);
    }

    [Fact]
    public void SA35a_preview_shows_the_bound_providers_scores()
    {
        var w = SaWorld.Create(extra: [new ToyFollowUpRules()]);
        w.Sq12();
        w.Run(new SetRuleBinding(Id(), FollowUpSlots.Signals.Name, ToyFollowUpRules.Score80, "Try the partner's score"), EvaCtx);

        Assert.Equal(80, Assert.Single(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp)).Score);
    }
}
