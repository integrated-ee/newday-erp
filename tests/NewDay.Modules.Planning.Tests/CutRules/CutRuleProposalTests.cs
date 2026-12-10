using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Planning.Tests.Proposals;
using NewDay.Modules.Planning.Tests.Rules;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.CutRules.CutRulesKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>
/// docs/specs/planning-extensions.md X3 scenarios PX64–PX67 and PX69: a set saved from a plan read under a bound cut rule
/// is validated, simulated, stored and accepted like any other (<c>planning.save-proposals</c> never asks a rule), its
/// basis covers the binding (stale on a rebinding, a stale-check failure when the provider is gone), a scheduled save under
/// a missing provider is refused as an input error, and every committed command re-simulates to the same decision.
/// </summary>
public sealed class CutRuleProposalTests
{
    /// <summary>Every proposal row of <c>planning.proposals</c> read with the company's rule session (every page), and their basis.</summary>
    private static async Task<(JsonObject[] Rows, string Basis)> RuleProposalsAsync(InMemoryKernel kernel, string items)
    {
        var rows = new List<JsonObject>();
        string? after = null;
        do
        {
            var page = await RulesKit.RulePageAsync(kernel, PlanningReadNames.Proposals, Filters(items, AsOf), after, limit: 2);
            rows.AddRange(page.Rows.Select(WireJson));
            after = page.Next;
        }
        while (after is not null);

        var basis = Txt(rows[0], "basis");
        Assert.All(rows, r => Assert.Equal(basis, Txt(r, "basis")));
        return ([.. rows], basis);
    }

    /// <summary>PX64's given and save: PX50 (MRP51, cut slot bound to toy.cut-cheapest), and agent G's S1 from the read.</summary>
    private static async Task<(CutWorld World, SaveProposals Save, ExecutionResult Saved)> Px64SavedAsync()
    {
        var w = CutRulesKit.Mrp51();
        RulesKit.Bind(w.Kernel, CutSlot, CutRuleToys.Cheapest);
        var (rows, basis) = await RuleProposalsAsync(w.Kernel, Door);
        var save = Save([.. rows.Select(ToInput)], "S1", basis, new ProposalScope([Door], 90));
        var saved = Commit(w.Kernel, save, G);
        return (w, save, saved);
    }

    [Fact]
    public async Task PX64_a_set_saved_from_PX50s_read_is_simulated_stored_and_accepted_like_any_other()
    {
        // [SCENARIO] PX64: Commit simulates first (same event, nothing written), then executes.
        var (w, save, saved) = await Px64SavedAsync();
        var d = w.Docs!;

        var event_ = Assert.Single(EventsOf<ProposalsSaved>(saved));
        Assert.Equal("PLN-1", event_.No);
        Assert.Equal(save.Basis, event_.Basis);
        Assert.Equal(["P-1", "P-2"], event_.Proposals.Select(p => p.Id));
        var p2 = event_.Proposals[1];
        Assert.Equal((Blank, "A"), (p2.ItemNo, p2.BomAlternative));
        Assert.Equal(["K-21 3"], p2.Cuts!.Select(c => $"{c.Lot} {N(c.Batches)}"));

        var accepted = Accept(w.Kernel, "S1");

        Assert.Equal(
        [
            ExpectedProduction(ProductionFollowUp("S1", "P-1"), Door, "1", 4m, null, Dec(12), Dec(14), "PLN-1/P-1"),
            ExpectedProduction(ProductionFollowUp("S1", "P-2"), Blank, "A", 0m, 3m, Dec(8), Dec(9), "PLN-1/P-2", (1, "K-21", 9m)),
        ], accepted.Steps.Skip(1).Select(StepText));
        Assert.Equal(2, OrderNumbers(accepted).Length);
        _ = d;
    }

    [Fact]
    public async Task PX64_the_saved_P_2_carries_PX50s_figures()
    {
        // [SCENARIO] PX64 "with PX50's figures": the record's P-2 (computed by the handler, planning.md decision 5).
        var (w, _, _) = await Px64SavedAsync();

        var record = await SetAsync(w.Kernel, "S1", RulesKit.RuleScope(w.Kernel));

        var p2 = Arr(record, "proposals").Single(p => Txt(p, "id") == "P-2");
        Assert.Equal((6m, 297m, 49.5m), (Num(p2, "quantity"), Num(p2, "totalCost"), Num(p2, "costPerUnit")));
        Assert.Empty(RecordWarnings(record));
    }

    [Fact]
    public async Task PX65_rebinding_the_cut_slot_to_built_in_makes_the_set_stale_but_accept_still_commits()
    {
        // [SCENARIO] PX65
        var (w, _, _) = await Px64SavedAsync();
        RulesKit.Bind(w.Kernel, CutSlot, RuleBindings.BuiltIn);

        var record = await SetAsync(w.Kernel, "S1", RulesKit.RuleScope(w.Kernel));

        Assert.Contains(RecordWarnings(record), x => x.StartsWith(ProposalsStale + " ", StringComparison.Ordinal));
        Assert.Equal("saved", Txt(record, "status"));
        Accept(w.Kernel, "S1");
    }

    [Fact]
    public async Task PX65_edge_without_a_change_the_set_from_the_bound_read_is_not_stale()
    {
        // The stale check recomputes the basis with the binding: unchanged state, no warning (so PX65's warning is the binding).
        var (w, _, _) = await Px64SavedAsync();

        var record = await SetAsync(w.Kernel, "S1", RulesKit.RuleScope(w.Kernel));

        Assert.DoesNotContain(RecordWarnings(record), x => x.StartsWith(ProposalsStale, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PX66_with_the_cut_provider_uninstalled_the_record_warns_stale_check_failed_and_still_renders()
    {
        // [SCENARIO] PX66 (PXE28: Accept and Discard are declared).
        var (w, _, _) = await Px64SavedAsync();
        var restarted = w.Kernel.Replay(ModuleCatalog.Build(PlanningKit.Modules()));

        var record = await SetRecordAsync(restarted, "S1", RulesKit.RuleScope(restarted));

        Assert.NotNull(record);
        Assert.Equal("saved", Txt(record, "status"));
        var warning = Assert.Single(Arr(record, "warnings"));
        Assert.Equal(StaleCheckFailed, Txt(warning, "code"));
        Assert.Equal(
            $"{{code={RuleProviderMissing}, provider={CutRuleToys.Cheapest}, slot={CutSlot}}}",
            WarningText(warning)[WarningText(warning).IndexOf('{', StringComparison.Ordinal)..]);
        var actions = restarted.Catalog.RecordReads.Single(r => r.Entity == SetEntity).Actions.Select(a => a.Command);
        Assert.Contains(AcceptName, actions);
        Assert.Contains(DiscardName, actions);
    }

    // ==== PX67: a scheduled save under a missing cut provider ===============================================================

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllowingPrincipals : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }

    [Fact]
    public async Task PX67_the_scheduled_save_is_refused_with_provider_missing_as_an_input_error_and_saves_no_set()
    {
        // [SCENARIO] PX67: MRP79's schedule; the cut slot bound to toy.cut-cheapest, then the catalog rebuilt without
        // toy.planning-rules. The input reads planning.proposals with the company's rules (as the host's read scope does).
        const string code = "planning-proposals";
        var w = CutRulesKit.Mrp51(new GPlanOptions { ExtraModules = [new SchedulerModule()] });
        Run(w.Kernel, new CreateSchedule(Id(), code, "Planning proposals",
            [new ScheduledStep(SaveName, JsonDocument.Parse("""{"locationCode":"PLANT","scope":{"itemNo":["DOOR"],"horizonDays":90}}""").RootElement.Clone())],
            new Recurrence("0 6 * * *", "Europe/Tallinn")));
        RulesKit.Bind(w.Kernel, CutSlot, CutRuleToys.Cheapest);
        var restarted = w.Kernel.Replay(ModuleCatalog.Build([.. PlanningKit.Modules(), new SchedulerModule()]));
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var runner = new ScheduleRunner(restarted, restarted.Catalog, restarted, restarted, new AllowingPrincipals(), clock, [new PlanningProposalsInput(_ => RulesKit.RuleScope(restarted))]);

        clock.Now = new DateTimeOffset(2026, 12, 7, 4, 0, 30, TimeSpan.Zero);
        var occurrence = new DateTimeOffset(2026, 12, 7, 4, 0, 0, TimeSpan.Zero);
        var reports = await runner.RunDueAsync(TestContexts.Default.Tenant, PlanningKit.Ct);

        // The first tick also reports the earlier range as Missed; the 7 Dec occurrence is the one run (as MRP79's RunOn).
        var report = Assert.Single(reports, r => r.Occurrence == occurrence);
        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        var run = Assert.Single(restarted.Log.Where(e => e.Stream == Schedules.Runs(Company, code)).Select(e => e.Event).OfType<ScheduleRunRecorded>(), r => r.Occurrence == occurrence);
        Assert.Equal(ScheduleRunOutcome.Refused, run.Outcome);
        var error = Assert.Single(run.Errors);
        Assert.Equal(RuleProviderMissing, error.Code);
        Assert.Equal(CutSlot, error.Args?.GetValueOrDefault("slot"));
        Assert.Empty(LogOf<ProposalsSaved>(restarted));
        Assert.Equal(0L, restarted.LastSequence(Company, PlnSeries));
    }

    // ==== PX69: re-simulation at the recorded read versions ===================================================================

    [Fact]
    public async Task PX69_each_committed_command_re_simulated_on_its_pre_state_gives_the_same_decision()
    {
        // [SCENARIO] PX69 (PXE29): the save and the acceptance of PX64, each simulated again on a replay of the log up to it.
        var w = CutRulesKit.Mrp51();
        RulesKit.Bind(w.Kernel, CutSlot, CutRuleToys.Cheapest);
        var (rows, basis) = await RuleProposalsAsync(w.Kernel, Door);
        var save = Save([.. rows.Select(ToInput)], "S1", basis, new ProposalScope([Door], 90));
        var beforeSave = w.Kernel.Replay();
        var saved = Commit(w.Kernel, save, G);
        var accept = new AcceptProposals(Id(), "S1");
        var beforeAccept = w.Kernel.Replay();
        var accepted = Commit(w.Kernel, accept, P);

        Assert.Equal(Outcome(saved), Outcome(beforeSave.Simulate(G, CommandPlan.Of(save))));
        Assert.Equal(Outcome(accepted), Outcome(beforeAccept.Simulate(P, CommandPlan.Of(accept))));
        Assert.Equal(2, accepted.Steps.Count - 1);
    }
}
