using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReservationRules.ReservationKit;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md §3, "Reservations: refusals, missing provider, concurrency", in
/// memory: RDN20–RDN23, RDN26 (re-simulation and replay), RDN27 and RDN28. RDN24 and RDN25 are on PostgreSQL
/// (<see cref="ReservationPostgresTests"/>).
/// </summary>
public sealed class ReservationRefusalTests
{
    // ==== RDN20 ===============================================================================================================

    [Fact]
    public void RDN20_an_answer_over_the_open_quantity_refuses_the_release_with_check_4()
    {
        // [SCENARIO] RDN20
        var w = World();
        Bind(w, ReservationToys.OverOpen);

        var result = Refuse(w, ReleaseOf(w.Mo91));

        var error = RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, ReservationToys.OverOpen);
        Assert.Equal(CheckText[4], ArgOf(error, "problem"));
        Assert.Equal(ProductionOrderStatus.Draft, StatusOf(w, w.Mo91));
        Assert.Null(ReservationOf(w, w.Mo91));
        Assert.Equal(0m, Stock(w.Kernel, Coil1000, Plant)!.Reserved);
    }

    // ==== RDN21 ===============================================================================================================

    [Theory]
    [InlineData(ReservationToys.UnknownLot, 2)]
    [InlineData(ReservationToys.OverLot, 3)]
    [InlineData(ReservationToys.DupLot, 1)]
    [InlineData(ReservationToys.SevenDecimals, 1)]
    [InlineData(ReservationToys.NullLots, 1)]
    [InlineData(ReservationToys.NullEntry, 1)]
    public void RDN21_each_invalid_answer_is_refused_with_its_checks_text_never_an_exception(string provider, int check)
    {
        // [SCENARIO] RDN21, review m2: null lists and null entries fail check 1 and never crash. A null result is the next test.
        var w = World();
        Bind(w, provider);

        var result = Refuse(w, ReleaseOf(w.Mo91));

        var error = RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, provider);
        Assert.Equal(CheckText[check], ArgOf(error, "problem"));
        Assert.Single(result.Errors);
        Assert.Equal(ProductionOrderStatus.Draft, StatusOf(w, w.Mo91));
    }

    [Fact]
    public void RDN21_a_null_result_is_provider_failed_never_an_exception()
    {
        // [SCENARIO] RDN21 as amended (0b1849a3): toy.null's null result never reaches the check; the kernel refuses it as
        // kernel.rule-provider-failed (rule-bindings RBE16).
        var w = World();
        Bind(w, ReservationToys.Null);

        var result = Refuse(w, ReleaseOf(w.Mo91));

        RuleRefusal(result, KernelErrorCodes.RuleProviderFailed, ReservationToys.Null);
        Assert.Single(result.Errors);
        Assert.Equal(ProductionOrderStatus.Draft, StatusOf(w, w.Mo91));
    }

    // ==== RDN22 ===============================================================================================================

    [Fact]
    public void RDN22_a_provider_that_throws_refuses_with_provider_failed_and_hides_the_exception_text()
    {
        // [SCENARIO] RDN22
        var w = World();
        Bind(w, ReservationToys.Throws);

        var result = Refuse(w, ReleaseOf(w.Mo91));

        var error = RuleRefusal(result, KernelErrorCodes.RuleProviderFailed, ReservationToys.Throws);
        Assert.Null(error.Field);
        Assert.DoesNotContain(ReservationToys.ThrowSecret, Json(result.Errors), StringComparison.Ordinal);
        Assert.Equal(ProductionOrderStatus.Draft, StatusOf(w, w.Mo91));
    }

    // ==== RDN23 ===============================================================================================================

    [Fact]
    public void RDN23_with_the_toy_module_uninstalled_a_release_is_refused_provider_missing_and_reserve_and_close_still_commit()
    {
        // [SCENARIO] RDN23. The spec lists "close MO-91; production.reserve MO-91 line 1 2"; a closed order takes no
        // reservation, so the reserve runs before the close here (both must commit and neither asks the rule).
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));
        var restarted = WithoutToys(w);

        var release = Refuse(restarted, ReleaseOf(w.Mo92));
        var error = RuleRefusal(release, KernelErrorCodes.RuleProviderMissing, ReservationToys.Priority);
        Assert.Equal(ProductionOrderStatus.Draft, StatusOf(restarted, w.Mo92));

        var reserve = Commit(restarted, ReserveOf(w.Mo91, 2m));
        Assert.Equal(2m, Reserved(restarted, w.Mo91));
        var close = Commit(restarted, CloseOrder(w.Mo91, CloseDate));
        Assert.Equal(0m, Reserved(restarted, w.Mo91));
        Assert.False(ReadsBinding(reserve, Company));
        Assert.False(ReadsBinding(close, Company));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
    }

    // ==== RDN26 ===============================================================================================================

    /// <summary>Re-simulates the audit record's decided command of <paramref name="committed"/> on <paramref name="at"/>, the world rebuilt to just before it.</summary>
    private static ExecutionResult Resimulate(ResWorld w, ResWorld at, ExecutionResult committed)
    {
        var decided = Assert.Single(w.Kernel.Audit, a => a.CommandId == committed.Steps[0].Command.CommandId).Command;
        return at.Kernel.Simulate(P, CommandPlan.Of(decided));
    }

    private static string Decision(ExecutionResult result) => Json(new
    {
        events = result.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        markers = Emitted<ProductionMaterialReserved>(result).Select(PendingReservation.RuleOf),
        errors = result.Errors,
    });

    [Theory]
    [InlineData(ReservationToys.Priority)]
    [InlineData(ReservationToys.LotsDesc)]
    [InlineData(PendingReservation.ReserveNone)]
    public void RDN26_re_simulating_each_committed_release_at_its_read_versions_gives_the_same_decision_rule_included(string provider)
    {
        // [SCENARIO] RDN26 for RDN10, RDN11 and RDN12. The state at a command's read versions is the state just before it
        // (one writer), so a twin world rebuilt with the same commands up to there is the world at its read versions.
        ResWorld Build()
        {
            var w = World();
            Bind(w, provider);
            if (provider == ReservationToys.Priority)
            {
                SetHold(w, w.Mo91, true);
            }

            return w;
        }

        var full = Build();
        var r91 = Commit(full, ReleaseOf(full.Mo91));
        var r92 = Commit(full, ReleaseOf(full.Mo92));
        Assert.All(Emitted<ProductionMaterialReserved>(r91).Concat(Emitted<ProductionMaterialReserved>(r92)), e => Assert.Equal(provider, PendingReservation.RuleOf(e)));

        var before91 = Build();
        Assert.Equal(Decision(r91), Decision(Resimulate(full, before91, r91)));
        var before92 = Build();
        Commit(before92, ReleaseOf(before92.Mo91) with { CommandId = r91.Steps[0].Command.CommandId });
        Assert.Equal(Decision(r92), Decision(Resimulate(full, before92, r92)));
    }

    [Fact]
    public void RDN26_replaying_the_log_gives_the_same_order_and_stock_states()
    {
        // [SCENARIO] RDN26, replay: RDN10, then RDN11's releases in the same history (toy.lots-desc bound later), folded
        // again from the log.
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReleaseOf(w.Mo92));
        Bind(w, ReservationToys.LotsDesc);
        Commit(w, ReleaseOf(w.Mo93));

        var replayed = w.Kernel.Replay();

        string[] categories = [ProductionStreams.OrderCategory, InventoryStreams.StockCategory, InventoryM2Streams.ReservationCategory];
        var compared = 0;
        foreach (var stream in w.Kernel.Streams().Keys.Where(s => categories.Contains(s.Category)))
        {
            compared++;
            Assert.Equal(Json(w.Kernel.Streams()[stream].State), Json(replayed.Streams()[stream].State));
        }

        Assert.True(compared >= 6, "The three orders, their reservations and the stock stream must be compared.");

        Assert.Equal(
            Json(w.Kernel.Log.Select(e => e.Event).OfType<ProductionMaterialReserved>().Select(PendingReservation.RuleOf)),
            Json(replayed.Log.Select(e => e.Event).OfType<ProductionMaterialReserved>().Select(PendingReservation.RuleOf)));
    }

    // ==== RDN27 ===============================================================================================================

    [Fact]
    public void RDN27_an_agent_may_not_bind_the_reservation_rule()
    {
        // [SCENARIO] RDN27 (RB30)
        var w = World(toys: false);

        var result = Refuse(w, new SetRuleBinding(Id(), Slot, PendingReservation.ReserveNone), TestContexts.AgentForUser);

        Assert.Contains(result.Errors, e => e.Code == RuleBindingErrorCodes.NeedsPerson);
        Assert.Equal(0L, w.Kernel.Load(RuleBindings.RecordOf(Company, Slot)).Version);
    }

    // ==== RDN28 ===============================================================================================================

    [Fact]
    public void RDN28_a_change_whose_answer_lowers_what_the_line_holds_is_refused_with_check_5()
    {
        // [SCENARIO] RDN28, review M1: toy.priority answers [] while the line holds 20 (set by production.reserve).
        var w = Rdn10();
        Commit(w, ReleaseOf(w.Mo91));
        Commit(w, ReserveOf(w.Mo91, 20m));
        var before = Json(new { r = ReservationOf(w, w.Mo91), o = w.Kernel.State<ProductionOrderState>(ProductionStreams.Order(Company, w.Mo91)) });

        var result = Refuse(w, ChangeTo(w.Mo91, 11m));

        var error = RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, ReservationToys.Priority);
        Assert.Equal(CheckText[5], ArgOf(error, "problem"));
        Assert.Equal(before, Json(new { r = ReservationOf(w, w.Mo91), o = w.Kernel.State<ProductionOrderState>(ProductionStreams.Order(Company, w.Mo91)) }));
        Assert.Equal(20m, Reserved(w, w.Mo91));
    }
}
