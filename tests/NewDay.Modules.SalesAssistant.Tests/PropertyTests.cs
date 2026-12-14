using System.Reflection;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Crm;
using static NewDay.Modules.SalesAssistant.Tests.RuleKit;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>docs/specs/sales-assistant.md section 10, the invariants (SA88–SA93).</summary>
public sealed class PropertyTests
{
    // ---- SA88 determinism and idempotent recording -------------------------------------------------------------------

    private static readonly Gen<(int[] Days, int AsOf)> Histories =
        Gen.Select(Gen.Int[0, 90].HashSet[4, 9], Gen.Int[0, 30], (days, asOf) => (days.Order().ToArray(), asOf));

    [Fact]
    public void SA88_the_same_state_and_asOf_give_the_same_signals_in_the_same_order_and_a_second_record_changes_nothing()
    {
        Histories.Sample(
            h =>
            {
                var w = SaWorld.Create();
                foreach (var day in h.Days)
                {
                    w.Order(T, Day(2026, 9, 1).AddDays(day));
                }

                w.Sq12();
                var asOf = Dec(1).AddDays(h.AsOf);
                w.At(asOf);

                Assert.Equal(w.SignalLines(asOf), w.SignalLines(asOf));
                var first = Assert.IsType<RecordFollowUps>(w.Prepare(asOf).Command);
                var second = Assert.IsType<RecordFollowUps>(w.Prepare(asOf).Command);
                Assert.Equal(first.Signals.Select(Line), second.Signals.Select(Line));

                w.Try(JuhanCtx, first);
                var versions = w.Kernel.RecordVersions.Count;
                var again = w.Try(JuhanCtx, second);
                Assert.Empty(again.Events);
                Assert.Equal(versions, w.Kernel.RecordVersions.Count);
            },
            iter: 12);
    }

    [Fact]
    public void SA88_the_built_in_rule_is_deterministic_and_its_answer_passes_its_own_check()
    {
        var requests = Gen.Select(Gen.Int[0, 120].HashSet[0, 14], Gen.Int[0, 30], Gen.Bool, Gen.Int[0, 20_000], Gen.Int[0, 20_000], (days, asOf, key, before, now) =>
            Request(
                Dec(1).AddDays(asOf),
                target: T,
                key: key,
                history: History(orders: [.. days.Order().Select(d => Day(2026, 8, 1).AddDays(d))], quarters: Quarters((Q(2025, 3), before), (Q(2026, 3), now))),
                quotes: [Sq12Fact(), Sq13Fact()],
                opportunities: [new OpportunityFact(O1, Mart, Nov(30), Nov(1), null)]));

        requests.Sample(
            request =>
            {
                var once = Evaluate(request);
                Assert.Equal(once.Select(Line), Evaluate(request).Select(Line));
                Assert.Null(FollowUpRules.Check(request, new FollowUpSignalsResult(once)));
                Assert.All(once, s => Assert.InRange(s.Score, 0, 1000));
            },
            iter: 300);
    }

    // ---- SA89 replay -------------------------------------------------------------------------------------------------

    private static ReadScope ScopeOver(InMemoryKernel k, DateOnly today, string reader) =>
        new(Tenant, Company, k, k, k.Explainer())
        {
            Today = today,
            TimeZone = Zone,
            Reader = new Actor(reader, ActorKind.Person),
            Committed = k,
            Rules = ReadSideRules.For(k.Catalog, k, JuhanCtx),
        };

    [Fact]
    public async Task SA89_replaying_the_events_rebuilds_the_same_follow_ups_list_and_activity_read_model()
    {
        var w = SaWorld.Create().Sa43Givens();
        w.Sq13();
        w.O1();
        w.RecordDay(Dec(13));
        var call = Id();
        w.Try(AnnaCtx, new LogInteraction(Id(), call, InteractionKind.Call, "Asked", Utc(Dec(13), 10), MariKask), new CompleteFollowUps(Id(), [FollowUpId(KeyId(K, FollowUpKind.QuoteFollowUp, Sq12), 1)], call));
        w.Run(new DismissFollowUp(Id(), FollowUpId(KeyId(T, FollowUpKind.OrderRhythm), 1), DismissReason.Seasonal), AnnaCtx);
        w.RecordDay(Dec(14));

        var replayed = w.Kernel.Replay();

        var ids = Log<FollowUpOpened>(w.Kernel).Select(o => o.FollowUpId).ToArray();
        Assert.NotEmpty(ids);
        Assert.Equal(ids.Select(id => Json(w.Kernel.State<FollowUpState>(FollowUpStream(id)))), ids.Select(id => Json(replayed.State<FollowUpState>(FollowUpStream(id)))));
        foreach (var person in new[] { Anna, Mart })
        {
            var before = await FollowUpReads.ListAsync(ScopeOver(w.Kernel, Dec(14), person), SaWorld.Reader(person, false), null, Ct);
            var after = await FollowUpReads.ListAsync(ScopeOver(replayed, Dec(14), person), SaWorld.Reader(person, false), null, Ct);
            Assert.Equal(before.Select(r => Json(r)), after.Select(r => Json(r)));
        }

        var preview = await FollowUpReads.PreviewAsync(ScopeOver(w.Kernel, Dec(20), Juhan), SaWorld.Reader(Juhan, true), new FollowUpPreviewRequest(Dec(20), null), Ct);
        replayed.RebuildReadModel(SalesAssistantReadNames.Activity);
        var rebuilt = await FollowUpReads.PreviewAsync(ScopeOver(replayed, Dec(20), Juhan), SaWorld.Reader(Juhan, true), new FollowUpPreviewRequest(Dec(20), null), Ct);
        Assert.Equal(Json(preview), Json(rebuilt));
        Assert.NotEmpty(preview.Signals);
    }

    // ---- SA90 at most one open follow-up per key ---------------------------------------------------------------------

    private static readonly Guid[] Keys =
    [
        KeyId(K, FollowUpKind.QuoteFollowUp, Sq12),
        KeyId(T, FollowUpKind.OrderRhythm),
        KeyId(K, FollowUpKind.QuoteExpiring, Sq13),
    ];

    /// <summary>The three signals of the property's world on 13 Dec (SQ-12 is SQ-12, SQ-13 is SQ-13).</summary>
    private static readonly FollowUpSignal[] Known =
    [
        Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 55, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(31))),
        Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 51, new FollowUpFacts(LastOrderOn: Nov(19), UsualIntervalDays: 9, Basis: RhythmBasis.Orders)),
        Signal(K, FollowUpKind.QuoteExpiring, Sq13, null, Anna, 61, new FollowUpFacts(QuoteId: Sq13, QuoteNo: "SQ-13", ValidUntil: Dec(15))),
    ];

    private static readonly Gen<Guid> AnId = Gen.Select(Gen.Int[0, 2], Gen.Int[1, 3], (key, episode) => FollowUpId(Keys[key], episode));

    private static readonly Gen<Command[]> Plans = Gen.Frequency(
        (4, Gen.Int[0, 7].Select(mask => new Command[] { new RecordFollowUps(Id(), Dec(13), [.. Known.Where((_, i) => (mask & (1 << i)) != 0)], BuiltIn) })),
        (2, Gen.Select(AnId, Gen.Bool, (id, tamm) =>
        {
            var call = Id();
            return new Command[] { new LogInteraction(Id(), call, InteractionKind.Call, "Call", Utc(Dec(13), 10), tamm ? TammContact : MariKask), new CompleteFollowUps(Id(), [id], call) };
        })),
        (2, Gen.Select(AnId, Gen.Int[14, 20], (id, day) => new Command[] { new SnoozeFollowUps(Id(), [id], Dec(day)) })),
        (2, Gen.Select(AnId, Gen.Enum<DismissReason>(), (id, reason) => new Command[] { new DismissFollowUp(Id(), id, reason) })),
        (2, AnId.Select(id => new Command[] { new ReopenFollowUp(Id(), id) })));

    private static InMemoryKernel PropertyWorld()
    {
        var w = SaWorld.Create();
        w.Sq12();
        w.Sq13();
        w.TOrders();
        return w.Kernel;
    }

    private static void AtMostOneOpenPerKey(InMemoryKernel k)
    {
        var opened = Log<FollowUpOpened>(k);
        var open = opened.Where(o => k.State<FollowUpState>(FollowUpStream(o.FollowUpId))!.Status == FollowUpStatus.Open).Select(o => new OpenEntry(o.KeyId, o.FollowUpId)).ToArray();
        Assert.All(open.GroupBy(e => e.KeyId), g => Assert.Single(g));

        var listed = "0123456789abcdef".SelectMany(b => k.State<OpenFollowUpsState>(OpenStream(b))?.Open ?? []).ToArray();
        Assert.Equal(open.OrderBy(e => e.FollowUpId), listed.OrderBy(e => e.FollowUpId));
        foreach (var bucket in "0123456789abcdef")
        {
            Assert.All(k.State<OpenFollowUpsState>(OpenStream(bucket))?.Open ?? [], e => Assert.Equal(bucket, Bucket(e.KeyId)));
        }

        foreach (var key in opened.Select(o => o.KeyId).Distinct())
        {
            var state = k.State<FollowUpKeyState>(KeyStream(key))!;
            Assert.Equal(open.SingleOrDefault(e => e.KeyId == key)?.FollowUpId, state.OpenId);
            Assert.Equal(opened.Count(o => o.KeyId == key), state.Episodes);
            Assert.Equal(FollowUpId(key, state.Episodes), state.LatestId);
        }
    }

    [Fact]
    public void SA90_at_most_one_open_follow_up_per_key_and_the_open_sets_list_exactly_the_open_ones()
    {
        KernelProperties.CheckSequences(PropertyWorld, Plans.Array[1, 12], AtMostOneOpenPerKey, iterations: 40);
    }

    // ---- SA91 preview equals record ----------------------------------------------------------------------------------

    [Fact]
    public void SA91_preview_for_a_day_equals_what_the_scheduled_input_records_that_day()
    {
        var w = SaWorld.Create().Sa43Givens();
        w.Sq13();
        w.O1();
        w.O2();
        var changes = new Dictionary<DateOnly, Action>
        {
            [Dec(15)] = () => w.Order(T, Dec(15)),
            [Dec(16)] = () => w.Run(new SetSalesAccount(Id(), K, Mart), JuhanCtx),
            [Dec(17)] = () => w.Interaction(InteractionKind.Meeting, Utc(Dec(17), 9), opportunity: O2),
            [Dec(18)] = () => w.Run(new AcceptSalesQuote(Id(), Sq12, Dec(18))),
        };

        for (var day = Dec(13); day <= Dec(20); day = day.AddDays(1))
        {
            w.At(day);
            if (changes.TryGetValue(day, out var change))
            {
                change();
            }

            var preview = w.Preview(day);
            var record = w.RecordDay(day);

            string Opened(FollowUpSignal s) => $"{Name(s.Kind)} {s.Target.Id:D} {s.SubjectId} {s.OwnerId} {s.Score}";
            Assert.Equal(
                preview.Signals.Where(s => s.Action == FollowUpPreviewAction.Open).Select(s => Opened(s.Signal)).Order(StringComparer.Ordinal),
                EventsOf<FollowUpOpened>(record).Select(o => $"{Name(o.Kind)} {o.Target.Id:D} {o.SubjectId} {o.OwnerId} {o.Score}").Order(StringComparer.Ordinal));
            Assert.Equal(
                preview.Signals.Where(s => s.Action == FollowUpPreviewAction.Refresh).Select(s => $"{s.FollowUpId} {s.Signal.OwnerId} {s.Signal.Score}").Order(StringComparer.Ordinal),
                EventsOf<FollowUpRefreshed>(record).Select(r => $"{r.FollowUpId} {r.OwnerId} {r.Score}").Order(StringComparer.Ordinal));
            Assert.Equal(preview.WouldResolve.Order(), EventsOf<FollowUpResolved>(record).Select(r => r.FollowUpId).Order());
            Assert.All(preview.Signals.Where(s => s.Action == FollowUpPreviewAction.Unchanged), s => Assert.DoesNotContain(record.Events, e => e.Event is FollowUpRefreshed r && r.FollowUpId == s.FollowUpId));
        }

        Assert.NotEmpty(Log<FollowUpResolved>(w.Kernel));
        Assert.NotEmpty(Log<FollowUpRefreshed>(w.Kernel));
    }

    // ---- SA92 scores, order and visibility ---------------------------------------------------------------------------

    [Fact]
    public void SA92_scores_are_0_to_1000_the_list_is_in_the_stated_order_and_a_reader_without_manage_all_sees_only_their_rows()
    {
        var w = SaWorld.Create().Sa43Givens();
        w.Sq13();
        w.O1();
        w.O2();
        foreach (var date in new[] { Oct(8), Oct(17), Oct(26), Nov(4) })
        {
            w.Order(L, date);
        }

        w.Run(new SetSalesAccount(Id(), K, Key: true), JuhanCtx);
        w.RecordDay(Dec(13));
        w.RecordDay(Dec(20));

        Assert.All(Log<FollowUpOpened>(w.Kernel), o => Assert.InRange(o.Score, 0, 1000));
        Assert.All(Log<FollowUpRefreshed>(w.Kernel), r => Assert.InRange(r.Score, 0, 1000));

        foreach (var (person, manageAll) in new[] { (Anna, false), (Mart, false), (Juhan, false), (Eva, false), (Juhan, true) })
        {
            var rows = w.List(person, manageAll, Dec(20));
            if (!manageAll)
            {
                Assert.All(rows, r => Assert.Equal(person, r.OwnerId));
            }

            for (var i = 1; i < rows.Count; i++)
            {
                Assert.True(rows[i - 1].RowScore >= rows[i].RowScore, $"Row {i} is out of RowScore order.");
                if (rows[i - 1].RowScore == rows[i].RowScore && rows[i - 1].TargetId == rows[i].TargetId)
                {
                    Assert.True(rows[i - 1].Score >= rows[i].Score, $"Row {i} is out of score order within its target.");
                }
            }

            foreach (var group in rows.GroupBy(r => (r.TargetId, r.OwnerId)))
            {
                var expected = group.Max(r => r.Score) + (10 * (group.Count() - 1));
                Assert.All(group, r => Assert.Equal(expected, r.RowScore));
                Assert.All(group, r => Assert.Equal(group.Select(g => g.Id).Order(), r.TargetFollowUpIds.Order()));
                var positions = group.Select(r => rows.ToList().IndexOf(r)).Order().ToArray();
                Assert.Equal(positions.Length - 1, positions[^1] - positions[0]);
            }
        }

        Assert.Equal(Log<FollowUpOpened>(w.Kernel).Length - Log<FollowUpResolved>(w.Kernel).Length, w.List(Juhan, true, Dec(20)).Count);
    }

    // ---- SA93 no free text -------------------------------------------------------------------------------------------

    private static readonly HashSet<string> AllowedStrings = new(StringComparer.Ordinal)
    {
        nameof(FollowUpSignal.SubjectKey), nameof(FollowUpSignal.OwnerId), nameof(FollowUpOpened.Source), nameof(FollowUpFacts.QuoteNo),
        nameof(FollowUpFacts.ProductGroup), nameof(FollowUpFacts.ReminderCode), nameof(FollowUpRunState.ExternalRef),
    };

    private static IEnumerable<string> StringMembers(Type type, string path, HashSet<Type> seen)
    {
        if (!seen.Add(type))
        {
            yield break;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.DeclaringType != typeof(Event) && p.Name != "EqualityContract"))
        {
            var t = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (t == typeof(string))
            {
                yield return $"{path}{property.Name}";
            }
            else if (t.IsGenericType && t.GetGenericArguments().Any(a => a == typeof(string)))
            {
                yield return $"{path}{property.Name}[]";
            }
            else if (t.IsGenericType && t.GetGenericArguments() is [var element] && element.Namespace == typeof(FollowUpState).Namespace)
            {
                foreach (var inner in StringMembers(element, $"{path}{property.Name}[].", seen))
                {
                    yield return inner;
                }
            }
            else if (t.Namespace == typeof(FollowUpState).Namespace && !t.IsEnum)
            {
                foreach (var inner in StringMembers(t, $"{path}{property.Name}.", seen))
                {
                    yield return inner;
                }
            }
        }
    }

    [Fact]
    public void SA93_no_follow_up_event_or_record_member_holds_free_text()
    {
        Type[] stored =
        [
            typeof(FollowUpOpened), typeof(FollowUpRefreshed), typeof(FollowUpResolved), typeof(FollowUpCompleted), typeof(FollowUpSnoozed),
            typeof(FollowUpDismissed), typeof(FollowUpReopened), typeof(FollowUpState), typeof(FollowUpKeyState), typeof(FollowUpFeedbackState),
            typeof(OpenFollowUpsState), typeof(FollowUpRunState), typeof(SalesAccountState),
        ];

        var strings = stored.SelectMany(t => StringMembers(t, t.Name + ".", [])).ToArray();

        Assert.All(strings, s => Assert.Contains(s.Split('.')[^1], AllowedStrings));
        Assert.Contains("FollowUpOpened.Facts.QuoteNo", strings);
    }

    [Fact]
    public void SA93_every_string_a_record_stores_was_checked_as_in_SA49()
    {
        // A label-shaped source and external ref, a quote number from the books: after a record every stored string is one of them.
        var w = SaWorld.Create().Sa43Givens();
        w.RecordDay(Dec(13));

        var stored = Json(new
        {
            events = w.Kernel.Log.Where(e => e.Stream.Category.StartsWith("sales-assistant.", StringComparison.Ordinal)).Select(e => (object)e.Event).ToArray(),
            records = w.Kernel.RecordVersions.Where(v => v.Record.Category.StartsWith("sales-assistant.", StringComparison.Ordinal)).Select(v => v.State).ToArray(),
        });

        Assert.Contains("\"SQ-12\"", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(KName, stored, StringComparison.Ordinal);
        Assert.DoesNotContain(TName, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("days", stored, StringComparison.Ordinal);
    }
}
