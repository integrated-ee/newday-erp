using System.Reflection;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Crm;
using NewDay.Modules.Reporting;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>docs/specs/sales-assistant.md section 7: the list, the home count and the agent read (SA72–SA82).</summary>
public sealed class ListTests
{
    private static readonly Guid Sq12Id = FollowUpId(KeyId(K, FollowUpKind.QuoteFollowUp, Sq12), 1);
    private static readonly Guid Sq13Id = FollowUpId(KeyId(K, FollowUpKind.QuoteExpiring, Sq13), 1);
    private static readonly Guid TId = FollowUpId(KeyId(T, FollowUpKind.OrderRhythm), 1);
    private static readonly Guid O1Id = FollowUpId(KeyId(K, FollowUpKind.OpportunityOverdue, O1), 1);
    private static readonly Guid LId = FollowUpId(KeyId(L, FollowUpKind.OrderRhythm), 1);

    /// <summary>SA72's givens: SA43 plus SQ-13 (SA17) and O1 (SA18), all recorded on 13 Dec; optionally L's rhythm (SA74).</summary>
    private static SaWorld Sa72(bool withL = false)
    {
        var w = SaWorld.Create().Sa43Givens();
        Assert.Equal("SQ-13", w.Sq13());
        w.O1();
        if (withL)
        {
            // Every 9 days, last 4 Nov: 39 days, threshold 18, late 21 → 66, no owner.
            foreach (var date in new[] { Oct(8), Oct(17), Oct(26), Nov(4) })
            {
                w.Order(L, date);
            }
        }

        w.RecordDay(Dec(13));
        return w;
    }

    private static Dictionary<string, string> Owner(string value) => new(StringComparer.Ordinal) { ["ownerId"] = value };

    [Fact]
    public void SA72_Annas_list_has_Ks_rows_first_with_RowScore_71_then_T_and_not_Marts_O1()
    {
        var w = Sa72();

        var rows = w.List(Anna, false, Dec(13));

        Assert.Equal([Sq13Id, Sq12Id, TId], rows.Select(r => r.Id));
        Assert.Equal([61, 55, 51], rows.Select(r => r.Score));
        Assert.Equal([71, 71, 51], rows.Select(r => r.RowScore));
        Assert.Equal([Sq12Id, Sq13Id], rows[0].TargetFollowUpIds.Order());
        Assert.Equal([Sq12Id, Sq13Id], rows[1].TargetFollowUpIds.Order());
        Assert.Equal([TId], rows[2].TargetFollowUpIds);
        Assert.Equal((TargetKind.Customer, K, KName, Anna, Dec(13)), (rows[0].TargetKind, rows[0].TargetId, rows[0].TargetName, rows[0].OwnerId!, rows[0].AsOf));
        Assert.Equal(TName, rows[2].TargetName);
    }

    [Fact]
    public void SA73_Mart_sees_only_O1_whatever_the_owner_filter_says()
    {
        var w = Sa72();

        var own = w.List(Mart, false, Dec(13));
        var filtered = w.List(Mart, false, Dec(13), Owner(Anna));

        Assert.Equal([O1Id], own.Select(r => r.Id));
        Assert.Equal((52, 52, Mart), (own[0].Score, own[0].RowScore, own[0].OwnerId!));
        Assert.Equal([O1Id], filtered.Select(r => r.Id));
    }

    [Fact]
    public void SA74_Juhan_sees_every_row_Annas_by_filter_and_the_unassigned_ones_and_salespersons_never_see_Ls()
    {
        var w = Sa72(withL: true);

        Assert.Equal([Sq13Id, Sq12Id, LId, O1Id, TId], w.List(Juhan, true, Dec(13)).Select(r => r.Id));
        Assert.Equal([Sq13Id, Sq12Id, TId], w.List(Juhan, true, Dec(13), Owner(Anna)).Select(r => r.Id));
        Assert.Equal([LId], w.List(Juhan, true, Dec(13), Owner("$unassigned")).Select(r => r.Id));
        Assert.Equal([LId], w.List(Juhan, true, Dec(13), new Dictionary<string, string> { ["targetId"] = L.ToString("D") }).Select(r => r.Id));
        Assert.Equal([O1Id], w.List(Juhan, true, Dec(13), new Dictionary<string, string> { ["kind"] = Name(FollowUpKind.OpportunityOverdue) }).Select(r => r.Id));
        Assert.Empty(w.List(Juhan, true, Dec(13), Owner("$me")));
        Assert.DoesNotContain(w.List(Anna, false, Dec(13), Owner("$unassigned")), r => r.Id == LId);
        Assert.DoesNotContain(w.List(Mart, false, Dec(13), Owner("$unassigned")), r => r.Id == LId);
    }

    [Fact]
    public void SA75_the_reasons_are_built_in_the_readers_language()
    {
        var w = Sa72();

        var et = w.List(Anna, false, Dec(13), language: "et").ToDictionary(r => r.Id, r => r.Reason);
        var en = w.List(Anna, false, Dec(13)).ToDictionary(r => r.Id, r => r.Reason);

        Assert.Equal("Pakkumine SQ-12 saadetud 1. dets (12 päeva tagasi); sellest saati pole suheldud", et[Sq12Id]);
        Assert.Equal("Viimane tellimus 19. nov (24 päeva tagasi), tavaliselt iga 9 päeva järel", et[TId]);
        Assert.Equal("Quote SQ-12 sent 1 Dec (12 days ago); no contact since", en[Sq12Id]);
        Assert.Equal("Last order 19 Nov (24 days ago), usually every 9 days", en[TId]);
        Assert.Equal("Quote SQ-13 is valid until 15 Dec (2 days left)", en[Sq13Id]);
        Assert.Equal("Pakkumine SQ-13 kehtib kuni 15. dets (jäänud 2 päeva)", et[Sq13Id]);
        Assert.Equal($"{O1Name}: expected to close 1 Dec (12 days ago)", Assert.Single(w.List(Mart, false, Dec(13))).Reason);
    }

    [Fact]
    public void SA76_day_counts_are_to_the_reads_today_and_one_takes_the_singular()
    {
        var w = Sa72();

        var en = w.List(Anna, false, Dec(14)).ToDictionary(r => r.Id, r => r.Reason);
        var et = w.List(Anna, false, Dec(14), language: "et").ToDictionary(r => r.Id, r => r.Reason);

        Assert.Equal("Quote SQ-12 sent 1 Dec (13 days ago); no contact since", en[Sq12Id]);
        Assert.Equal("Last order 19 Nov (25 days ago), usually every 9 days", en[TId]);
        Assert.Equal("Quote SQ-13 is valid until 15 Dec (1 day left)", en[Sq13Id]);
        Assert.Equal("Pakkumine SQ-13 kehtib kuni 15. dets (jäänud 1 päev)", et[Sq13Id]);
    }

    [Fact]
    public void Labels_a_date_outside_the_reads_year_carries_the_year()
    {
        var w = Sa72();

        var en = w.List(Anna, false, Day(2027, 1, 5)).ToDictionary(r => r.Id, r => r.Reason);

        Assert.Equal("Last order 19 Nov 2026 (47 days ago), usually every 9 days", en[TId]);
    }

    [Fact]
    public void Labels_a_call_since_the_quote_shows_the_last_contact()
    {
        var w = SaWorld.Create();
        w.Sq12();
        w.Interaction(InteractionKind.Call, Utc(Dec(3), 10), MariKask);
        w.RecordDay(Dec(13));

        var reason = Assert.Single(w.List(Anna, false, Dec(13))).Reason;

        Assert.Equal("Quote SQ-12 sent 1 Dec (12 days ago); last contact 3 Dec (10 days ago)", reason);
    }

    // ---- the home count (SA77) ---------------------------------------------------------------------------------------

    private static async Task<WorkFigure> FollowUpsFigure(SaWorld w, string person)
    {
        var figures = await new KeyFiguresService(w.Kernel.Catalog, w.Scope(Dec(13), person), op => op != "reporting.read").ReadAsync(new KeyFiguresRequest(Dec(13)), Ct);
        return Assert.Single(figures.Work, f => f.Code == "follow-ups");
    }

    [Fact]
    public async Task SA77_the_home_work_list_counts_the_readers_own_follow_ups_and_links_to_the_list_with_ownerId_me()
    {
        var w = Sa72();

        var anna = await FollowUpsFigure(w, Anna);
        var mart = await FollowUpsFigure(w, Mart);

        Assert.Equal((3, 1), (anna.Count, mart.Count));
        Assert.Equal(("Follow-ups", "Järelkontaktid"), (anna.Labels["en"], anna.Labels["et"]));
        Assert.Equal((KeyFigureLinkKind.List, SalesAssistantReadNames.FollowUpList), (anna.Link.Kind, anna.Link.Target));
        Assert.Equal([new KeyFigureLinkParameter("ownerId", "$me")], anna.Link.Parameters);
    }

    [Fact]
    public async Task SA77_with_the_feature_off_the_count_is_0()
    {
        var w = SaWorld.Create(enabled: false).Sa43Givens();

        Assert.Equal(0, (await FollowUpsFigure(w, Anna)).Count);
    }

    // ---- the agent read (SA78) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task SA78_an_agent_acting_for_Anna_reads_Annas_rows()
    {
        var w = Sa72();
        var scope = w.Scope(Dec(13), Anna) with { Reader = new Actor("agent-1", ActorKind.Agent) };

        var rows = await FollowUpReads.ListAsync(scope, SaWorld.Reader(Anna, false), null, Ct);

        Assert.Equal(w.List(Anna, false, Dec(13)).Select(r => Json(r)), rows.Select(r => Json(r)));
    }

    [Fact]
    public void SA78_the_list_is_an_agent_readable_query_whose_reason_is_company_text()
    {
        var catalog = SaWorld.Create(enabled: false).Kernel.Catalog;
        Assert.Contains(catalog.Queries, q => q.Name == SalesAssistantReadNames.FollowUpList);

        var reason = typeof(FollowUpListRow).GetConstructors().Single().GetParameters().Single(p => p.Name == nameof(FollowUpListRow.Reason));
        var attribute = reason.GetCustomAttribute<AgentVisibleAttribute>() ?? typeof(FollowUpListRow).GetProperty(nameof(FollowUpListRow.Reason))!.GetCustomAttribute<AgentVisibleAttribute>();
        Assert.NotNull(attribute);
        Assert.Equal(TrustReasons.CompanyText, attribute.Reason);
    }

    [Fact]
    public async Task SA78_the_catalog_query_resolves_ownerId_me_to_the_reader()
    {
        var w = Sa72();
        var query = Assert.Single(w.Kernel.Catalog.Queries, q => q.Name == SalesAssistantReadNames.FollowUpList);

        var page = await query.Read(w.Scope(Dec(13), Anna), new QueryRequest(Owner("$me"), null, 100), Ct);

        var ids = page.Rows.Select(r => JsonDocument.Parse(KernelJson.Serialize(r)).RootElement.GetProperty("id").GetGuid());
        Assert.Equal([Sq13Id, Sq12Id, TId], ids);
    }

    // ---- preview (SA79, SA80) ----------------------------------------------------------------------------------------

    private static string[] Marks(FollowUpPreviewResult preview) =>
        [.. preview.Signals.Select(s => $"{s.FollowUpId} {Name(s.Action)} {s.Signal.Score}").Order(StringComparer.Ordinal)];

    [Fact]
    public void SA79_Juhans_preview_for_14_Dec_marks_every_row_refresh_with_the_new_scores_and_writes_nothing()
    {
        var w = Sa72();
        var log = w.Kernel.Log.Count;
        var versions = w.Kernel.RecordVersions.Count;
        string Mark(Guid id, int score) => $"{id} {Name(FollowUpPreviewAction.Refresh)} {score}";

        var stored = w.Preview(Dec(14));
        var unsaved = w.Preview(Dec(14), settings: Defaults() with { QuoteFollowUpDays = 14 });

        Assert.Equal(new[] { Mark(Sq13Id, 62), Mark(Sq12Id, 56), Mark(TId, 52), Mark(O1Id, 53) }.Order(StringComparer.Ordinal), Marks(stored));
        Assert.Empty(stored.WouldResolve);
        Assert.Equal(new[] { Mark(Sq13Id, 62), Mark(TId, 52), Mark(O1Id, 53) }.Order(StringComparer.Ordinal), Marks(unsaved));
        Assert.Equal([Sq12Id], unsaved.WouldResolve);
        Assert.Equal((Dec(14), log, versions), (stored.AsOf, w.Kernel.Log.Count, w.Kernel.RecordVersions.Count));
    }

    [Fact]
    public void SA79_a_signal_with_unchanged_owner_score_and_facts_is_marked_unchanged()
    {
        var w = Sa72();

        var preview = w.Preview(Dec(13));

        Assert.All(preview.Signals, s => Assert.Equal(FollowUpPreviewAction.Unchanged, s.Action));
        Assert.Equal(4, preview.Signals.Count);
    }

    [Fact]
    public void SA80_Marts_preview_has_only_his_own_signals()
    {
        var w = Sa72();

        var preview = w.Preview(Dec(14), person: Mart, manageAll: false, settings: Defaults() with { OpportunityOverdue = false, QuoteFollowUpDays = 14 });

        Assert.Empty(preview.Signals);
        Assert.Equal([O1Id], preview.WouldResolve);
        Assert.Equal([$"{O1Id} {Name(FollowUpPreviewAction.Refresh)} 53"], Marks(w.Preview(Dec(14), person: Mart, manageAll: false)));
    }

    // ---- the customer record (SA82) ----------------------------------------------------------------------------------

    [Fact]
    public void SA82_Ks_record_has_a_Follow_ups_related_list_of_follow_up_history()
    {
        var w = SaWorld.Create(enabled: false);

        var customer = Assert.Single(w.Kernel.Catalog.RecordReads, r => r.Entity == "customer");

        var related = Assert.Single(customer.Related, r => r.Query == SalesAssistantReadNames.FollowUpHistory);
        Assert.Equal(("Follow-ups", "Järelkontaktid"), (related.Labels["en"], related.Labels["et"]));
    }

    [Fact]
    public async Task SA82_the_history_of_K_has_every_status_newest_first_and_a_salesperson_sees_only_their_own()
    {
        var w = Sa72();
        var call = Id();
        w.Try(AnnaCtx, new LogInteraction(Id(), call, InteractionKind.Call, "Asked", Utc(Dec(13), 10), MariKask), new CompleteFollowUps(Id(), [Sq12Id], call));
        w.At(Dec(14));
        w.Run(new AcceptSalesQuote(Id(), Sq12, Dec(14)));
        w.RecordDay(Dec(14));
        var filter = new Dictionary<string, string> { ["targetId"] = K.ToString("D") };

        var anna = await FollowUpReads.HistoryAsync(w.Scope(Dec(14), Anna), SaWorld.Reader(Anna, false), filter, Ct);
        var mart = await FollowUpReads.HistoryAsync(w.Scope(Dec(14), Mart), SaWorld.Reader(Mart, false), filter, Ct);

        Assert.Equal([Sq12Id, Sq13Id], anna.Select(r => r.Id).Order());
        Assert.Equal(FollowUpStatus.Completed, Assert.Single(anna, r => r.Id == Sq12Id).Status);
        Assert.Equal(FollowUpStatus.Open, Assert.Single(anna, r => r.Id == Sq13Id).Status);
        Assert.Equal([O1Id], mart.Select(r => r.Id));
        Assert.True(anna.Zip(anna.Skip(1)).All(p => p.First.OpenedOn >= p.Second.OpenedOn));
    }

    [Fact]
    public async Task SA82_history_puts_a_newer_episode_before_an_older_one()
    {
        var w = Sa72();
        var tKey = KeyId(T, FollowUpKind.OrderRhythm);
        w.At(Dec(14));
        var order = w.Order(T, Dec(14));
        w.RecordDay(Dec(14));
        w.Run(new NewDay.Modules.Orders.CancelSalesOrder(Id(), order));
        w.RecordDay(Dec(15));

        var history = await FollowUpReads.HistoryAsync(w.Scope(Dec(15), Anna), SaWorld.Reader(Anna, false), new Dictionary<string, string> { ["targetId"] = T.ToString("D") }, Ct);

        Assert.Equal([FollowUpId(tKey, 2), TId], history.Select(r => r.Id));
        Assert.Equal([FollowUpStatus.Open, FollowUpStatus.Resolved], history.Select(r => r.Status));
    }
}
