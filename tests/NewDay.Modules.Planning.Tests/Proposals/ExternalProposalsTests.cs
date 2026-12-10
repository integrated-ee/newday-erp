using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Planning.Tests.Rules;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/planning-extensions.md X2, PX30–PX44 (PX37 is a host test): an outside planner (<c>acme-aps</c>, an agent
/// with <c>planning.propose</c> only) saves its own proposals with <c>source</c> and <c>externalRef</c> and no basis; the
/// set is validated like any other, shown as <i>External</i> with who saved it, re-checked on the record instead of the
/// stale check, accepted only by a person through the same acceptance path, and superseded like any other set.
/// </summary>
public sealed class ExternalProposalsTests
{
    private const string AcmeSource = "acme-aps";
    private const string Run77 = "RUN-77";

    /// <summary>PX30's command: MRP71's proposals with source acme-aps and externalRef RUN-77, no scope, no basis (set X1, PXE24).</summary>
    private static SaveProposals Px30Save(string setId = "X1") => Save(Mrp71Proposals(), setId: setId, source: AcmeSource, externalRef: Run77);

    /// <summary>PX30: MRP51's state, the set X1 saved by acme-aps.</summary>
    private static (InMemoryKernel Kernel, GPlanDocs Docs, ExecutionResult Saved) Px30()
    {
        var (k, d) = Mrp51();
        var saved = Commit(k, Px30Save(), AcmeAps);
        return (k, d, saved);
    }

    private static string StoredText(SavedProposal p) => Canon(WireJson(p));

    // ==== PX30, PX31 =======================================================================================================

    [Fact]
    public void PX30_acme_aps_saves_its_own_proposals_with_source_and_externalRef_and_the_handler_computes_MRP71s_figures()
    {
        // [SCENARIO] PX30 (simulated first by Commit: the same result, nothing written).
        var (k, _, result) = Px30();

        Assert.Equal("PLN-1", No(result, PlnSeries));
        var saved = Assert.Single(EventsOf<ProposalsSaved>(result));
        Assert.Equal(("X1", AcmeSource, Run77, 0L, (string?)null, (ProposalScope?)null), (saved.SetId, saved.Source, saved.ExternalRef, saved.AcceptanceVersion, saved.Basis, saved.Scope));
        Assert.Equal(new Actor("acme-aps", ActorKind.Agent), saved.SavedBy);

        // The same computed figures as MRP71 saved by agent G without a source.
        var (baseline, _) = Mrp51();
        var mrp71 = Assert.Single(EventsOf<ProposalsSaved>(Commit(baseline, Save(Mrp71Proposals(), setId: "X1"), G)));
        Assert.Equal(mrp71.Proposals.Select(StoredText), saved.Proposals.Select(StoredText));
        Assert.Equal(6m, saved.Proposals.Single(p => p.Id == "P-2").Quantity);
        Assert.Equal(297.00m, saved.Proposals.Single(p => p.Id == "P-2").TotalCost);
    }

    [Fact]
    public async Task PX31_the_record_shows_origin_external_the_source_the_saver_and_the_external_ref_with_no_warnings()
    {
        // [SCENARIO] PX31
        var (k, _, _) = Px30();

        var record = await SetAsync(k, "X1");

        Assert.Equal(("external", AcmeSource, Run77, "saved"), (Txt(record, "origin"), Txt(record, "source"), Txt(record, "externalRef"), Txt(record, "status")));
        Assert.Equal("acme-aps", Txt(record["savedBy"]!.AsObject(), "id"));
        Assert.Empty(RecordWarnings(record));
    }

    [Fact]
    public async Task PX31_a_set_with_a_basis_has_origin_plan_and_no_source()
    {
        // [SCENARIO] PX31 / X2: "Based on plan read" when the set has a basis.
        var (k, _, _, _) = await Mrp70Async();

        var record = await SetAsync(k, "S1");

        Assert.Equal("plan", Txt(record, "origin"));
        Assert.Null(Opt(record, "source"));
        Assert.Null(Opt(record, "externalRef"));
    }

    // ==== PX32–PX34 ========================================================================================================

    [Fact]
    public void PX32_a_basis_without_a_scope_is_scope_required_and_a_scope_without_a_basis_is_saved()
    {
        // [SCENARIO] PX32
        var (k, _) = Mrp51();

        ErrorOn(Refused(k, Save(Mrp71Proposals(), basis: "any-basis"), AcmeAps), ScopeRequired, "scope");
        Commit(k, Save(Mrp71Proposals(), scope: new ProposalScope([Door], 90)), AcmeAps);
    }

    public static TheoryData<string?, string?, string, string> BadSourceOrRef() => new()
    {
        // source, externalRef, code, max
        { "", null, SourceInvalid, "50" },
        { "acme aps", null, SourceInvalid, "50" },
        { new string('a', 51), null, SourceInvalid, "50" },
        { "<script>", null, SourceInvalid, "50" },
        { "acme-aps; DROP", null, SourceInvalid, "50" },
        { null, new string('R', 101), ExternalRefInvalid, "100" },
        { null, "RUN\n77", ExternalRefInvalid, "100" },
        { null, "RUN\u000777", ExternalRefInvalid, "100" },
    };

    [Theory]
    [MemberData(nameof(BadSourceOrRef))]
    public void PX33_PX34_an_invalid_source_or_externalRef_is_refused_on_its_field_with_max(string? source, string? externalRef, string code, string max)
    {
        // [SCENARIO] PX33, PX34
        var (k, _) = Mrp51();

        var error = ErrorOn(Refused(k, Save(Mrp71Proposals(), source: source, externalRef: externalRef), AcmeAps), code, code == SourceInvalid ? "source" : "externalRef");

        Assert.Equal(max, ArgText(error, "max"));
    }

    [Fact]
    public async Task PX33_the_longest_valid_source_and_externalRef_are_saved_and_markup_is_stored_as_given()
    {
        // [SCENARIO] PX33 boundary; PX34: "An externalRef or note containing markup is stored as given and shown as text".
        var (k, _) = Mrp51();
        var source = "a.B_9-" + new string('z', 44);
        var externalRef = "<b>RUN</b> & " + new string('x', 87);
        Assert.Equal((50, 100), (source.Length, externalRef.Length));

        Commit(k, Save(Mrp71Proposals(), setId: "X1", source: source, externalRef: externalRef, note: "<img src=x onerror=alert(1)>"), AcmeAps);

        var record = await SetAsync(k, "X1");
        Assert.Equal((source, externalRef, "<img src=x onerror=alert(1)>"), (Txt(record, "source"), Txt(record, "externalRef"), Txt(record, "note")));
    }

    // ==== PX35, PX44: one acceptance path ==================================================================================

    private static string[] Px44FollowUps() =>
    [
        ExpectedProduction(ProductionFollowUp("X1", "P-1"), Door, "1", 4m, null, Dec(12), Dec(14), "PLN-1/P-1"),
        ExpectedProduction(ProductionFollowUp("X1", "P-2"), Blank, "A", 0m, 3m, Dec(8), Dec(9), "PLN-1/P-2", (1, "K-21", 9m)),
    ];

    [Fact]
    public async Task PX44_the_baseline_an_agents_MRP71_set_X1_accepted_by_P_gives_one_production_order_per_proposal()
    {
        // [SCENARIO] PX44
        var (k, _) = Mrp51();
        Commit(k, Save(Mrp71Proposals(), setId: "X1"), G);

        var result = Accept(k, "X1");

        Assert.Equal(Px44FollowUps(), result.Steps.Skip(1).Select(StepText));
        Assert.All(OrderNumbers(result), no => Assert.Equal(Manufacturing.ProductionOrderStatus.Draft, Order(k, no)!.Status));
        var record = await SetAsync(k, "X1");
        Assert.Equal("external", Txt(record, "origin"));
        Assert.Equal(TestContexts.AgentForUser.Actor.Id, Txt(record["savedBy"]!.AsObject(), "id"));
    }

    [Fact]
    public void PX35_accepting_acme_aps_set_gives_the_same_follow_ups_ids_and_orders_as_the_baseline()
    {
        // [SCENARIO] PX35
        var (k, _, _) = Px30();
        var (baseline, _) = Mrp51();
        Commit(baseline, Save(Mrp71Proposals(), setId: "X1"), G);

        var external = Accept(k, "X1");
        var reference = Accept(baseline, "X1");

        Assert.Equal(Px44FollowUps(), external.Steps.Skip(1).Select(StepText));
        Assert.Equal(reference.Steps.Skip(1).Select(StepText), external.Steps.Skip(1).Select(StepText));
        Assert.Equal(OrderNumbers(reference), OrderNumbers(external));
        Assert.Equal(
            Assert.Single(EventsOf<ProposalsAccepted>(reference)).FollowUps.Select(f => f.CommandId),
            Assert.Single(EventsOf<ProposalsAccepted>(external)).FollowUps.Select(f => f.CommandId));
    }

    // ==== PX36, PX38: only a person accepts ================================================================================

    [Fact]
    public void PX36_agent_G_acting_for_P_cannot_accept()
    {
        // [SCENARIO] PX36
        var (k, _, _) = Px30();

        var error = ErrorOn(Refused(k, new AcceptProposals(Id(), "X1"), G), AcceptNeedsPerson, "setId");

        Assert.Equal("person-required", error.Rule);
        Assert.Equal(AcceptName, error.Suggestion?.Command);
    }

    public static TheoryData<ActorKind> NotPersons() => [ActorKind.Agent, ActorKind.Plugin, ActorKind.System];

    [Theory]
    [MemberData(nameof(NotPersons))]
    public async Task PX38_any_actor_that_is_not_a_person_is_refused_whatever_its_scopes(ActorKind kind)
    {
        // [SCENARIO] PX38: the scope passes (the in-process kernel checks no scope), the person rule does not.
        var (k, _, _) = Px30();
        var context = TestContexts.Default with { Actor = new Actor("acme-aps", kind), OnBehalfOf = null };

        ErrorOn(Refused(k, new AcceptProposals(Id(), "X1"), context), AcceptNeedsPerson, "setId");
        Assert.Equal("saved", Txt(await SetAsync(k, "X1"), "status"));
    }

    // ==== PX39: supersession is the same for both origins ===================================================================

    [Fact]
    public async Task PX39_S1_with_a_basis_accepted_first_supersedes_E1_without_one()
    {
        // [SCENARIO] PX39
        var (k, _) = Mrp51();
        var (s1, _) = await SaveFromReadAsync(k, "S1");
        Commit(k, s1, G);
        Commit(k, Px30Save("E1"), AcmeAps);

        Accept(k, "S1");

        Assert.Equal($"{ProposalsSuperseded} setId {{current=1, savedAt=0}}", ErrorText(ErrorOn(Refused(k, new AcceptProposals(Id(), "E1"), P), ProposalsSuperseded, "setId")));
    }

    [Fact]
    public async Task PX39_E1_accepted_first_supersedes_S1()
    {
        // [SCENARIO] PX39, the reverse order.
        var (k, _) = Mrp51();
        var (s1, _) = await SaveFromReadAsync(k, "S1");
        Commit(k, s1, G);
        Commit(k, Px30Save("E1"), AcmeAps);

        Accept(k, "E1");

        Assert.Equal($"{ProposalsSuperseded} setId {{current=1, savedAt=0}}", ErrorText(ErrorOn(Refused(k, new AcceptProposals(Id(), "S1"), P), ProposalsSuperseded, "setId")));
    }

    // ==== PX40: the validity re-check of a set without a basis ==============================================================

    [Fact]
    public async Task PX40_after_30_m_of_K_21_are_issued_the_record_shows_the_validators_refusal_as_a_warning_and_acceptance_still_runs()
    {
        // [SCENARIO] PX40. Acceptance: the warning does not block; the follow-ups' own checks apply, and K-21 still has
        // stock, so production.create-order's planned lot is valid (erratum PXE26).
        var (k, _, _) = Px30();
        Run(k, StockOut(AsOf, Plant, ILine(Coil2000, 30m, "K-21")));

        var record = await SetAsync(k, "X1");

        Assert.Equal(["planning.cut-over-length proposals[1].cuts[0].batches {available=3, lot=K-21, needed=9}"], RecordWarnings(record));
        Assert.DoesNotContain(RecordWarnings(record), w => w.StartsWith(ProposalsStale, StringComparison.Ordinal));
        Accept(k, "X1");
    }

    [Fact]
    public async Task PX40_a_set_with_a_basis_gets_the_stale_check_not_the_validity_recheck()
    {
        // [SCENARIO] X2 decision 11: the re-check is for sets without a basis; a set with one gets proposals-stale instead.
        var (k, _, _, _) = await Mrp70Async();
        Run(k, StockOut(AsOf, Plant, ILine(Coil1000, 6m, "K-23")));

        var warnings = RecordWarnings(await SetAsync(k, "S1"));

        Assert.Contains(warnings, w => w.StartsWith(ProposalsStale + " ", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, w => w.StartsWith(CutOverLength, StringComparison.Ordinal));
    }

    // ==== PX41: the stale check under a missing rule provider ===============================================================

    [Fact]
    public async Task PX41_with_the_sourcing_rule_bound_to_an_uninstalled_provider_the_record_warns_stale_check_failed_and_still_renders()
    {
        // [SCENARIO] PX41
        var spy = new PlanningRuleSpy();
        var (k, _) = Mrp51(RulesKit.WithToys(spy));
        // PXE33: MRP51 alone has no purchase need, so its plan never asks the sourcing rule and a missing provider could
        // not refuse the recomputation (rule-bindings §2: the bound provider runs only when the slot is asked). A released
        // sale of COIL-1000 (in DOOR's scope) beyond its stock and receipts gives the plan a purchase need.
        ReleasedSale(k, Coil1000, 100m, Dec(28));
        var (save, _) = await SaveFromReadAsync(k, "S1");
        Assert.Contains(save.Proposals, p => p.Kind == ProposalKind.Purchase && p.ItemNo == Coil1000);
        Commit(k, save, G);
        RulesKit.Bind(k, PlanningRules.SourcingChoiceSlot, "toy.prefer-v2");
        var restarted = k.Replay(ModuleCatalog.Build(PlanningKit.Modules()));

        var record = await SetRecordAsync(restarted, "S1", RulesKit.RuleScope(restarted));

        Assert.NotNull(record);
        Assert.Equal("saved", Txt(record, "status"));
        var warning = Assert.Single(Arr(record, "warnings"));
        Assert.Equal(StaleCheckFailed, Txt(warning, "code"));
        Assert.Equal(
            $"{{code=kernel.rule-provider-missing, provider=toy.prefer-v2, slot={PlanningRules.SourcingChoiceSlot}}}",
            WarningText(warning)[(WarningText(warning).IndexOf('{', StringComparison.Ordinal))..]);
        var actions = restarted.Catalog.RecordReads.Single(r => r.Entity == SetEntity).Actions.Select(a => a.Command);
        Assert.Contains(AcceptName, actions);
        Assert.Contains(DiscardName, actions);
    }

    // ==== PX42: the origin filter ===========================================================================================

    [Fact]
    public async Task PX42_the_set_list_filtered_by_origin_lists_the_external_set_once_under_external()
    {
        // [SCENARIO] PX42 (with MRP70's S1 next to it, so the filter has something to leave out).
        var (k, _, _) = Px30();
        var (save, _) = await SaveFromReadAsync(k, "S1");
        Commit(k, save, G);

        var external = await SetListAsync(k, ("origin", "external"));
        var plan = await SetListAsync(k, ("origin", "plan"));

        Assert.Equal(["X1"], external.Select(r => Txt(r, "setId")));
        Assert.Equal(["S1"], plan.Select(r => Txt(r, "setId")));
    }

    // ==== PX43: re-simulation at the recorded read versions =================================================================

    [Fact]
    public void PX43_each_committed_command_re_simulated_on_its_pre_state_gives_the_same_decision()
    {
        // [SCENARIO] PX43: the state each command read is the log up to it (a replay of the kernel just before it).
        var (k, _) = Mrp51();
        var save = Px30Save();
        var beforeSave = k.Replay();
        var saved = Commit(k, save, AcmeAps);
        var accept = new AcceptProposals(Id(), "X1");
        var beforeAccept = k.Replay();
        var accepted = Commit(k, accept, P);

        Assert.Equal(Outcome(saved), Outcome(beforeSave.Simulate(AcmeAps, CommandPlan.Of(save))));
        Assert.Equal(Outcome(accepted), Outcome(beforeAccept.Simulate(P, CommandPlan.Of(accept))));
    }
}
