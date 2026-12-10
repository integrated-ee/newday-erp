using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReservationRules.ReservationKit;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// The reservation half of docs/specs/reservation-due-date-numbering-rules.md's invariants on <see cref="ReservationWorlds"/>
/// with G-TOY-RES and random bindings, valid and invalid, in memory: RDN201, RDN202, RDN210, RDN211, RDN212, RDN213 and
/// RDN214. RDN200 is <see cref="Rdn200GoldenTests"/>; the PostgreSQL forms of RDN210 are RDN24 and RDN25.
/// </summary>
public sealed class ReservationPropertyTests
{
    private const int Worlds = 40;

    private static readonly HashSet<string> RuleCodes = new(StringComparer.Ordinal)
    {
        KernelErrorCodes.RuleResultInvalid, KernelErrorCodes.RuleProviderFailed, KernelErrorCodes.RuleProviderMissing,
    };

    private static (InMemoryKernel Kernel, ReservationSpy Spy) Fresh()
    {
        var spy = new ReservationSpy();
        return (ReservationWorlds.Fresh(ModulesWith(spy)), spy);
    }

    // ==== RDN201 ==============================================================================================================

    [Fact]
    public void RDN201_for_every_gathered_request_the_built_in_answer_passes_the_check_and_is_what_the_chain_starts_from()
    {
        // [INVARIANT] RDN201, first half. Bound to toy.priority with no toy-priority record: every request the command side
        // gathers reaches the spy with `previous` = the built-in answer.
        var asks = 0;
        for (var seed = 1; seed <= Worlds; seed++)
        {
            var (kernel, spy) = Fresh();
            Run(kernel, new SetRuleBinding(Id(), Slot, ReservationToys.Priority));
            spy.Reset();
            ReservationWorlds.Play(kernel, seed);

            foreach (var ask in spy.Asks)
            {
                asks++;
                var builtIn = PendingReservation.Slot.Initial(ask.Request);
                Assert.Equal(LotTexts(builtIn.Lots), LotTexts(ask.Previous.Lots));
                Assert.Null(PendingReservation.Slot.Check(ask.Request, builtIn));
                Assert.Equal(ask.Request.Lots.Select(l => l.Lot).Order(StringComparer.Ordinal), ask.Request.Lots.Select(l => l.Lot));
                Assert.All(ask.Request.Lots, l => Assert.True(l.OnHand > 0m && l.Free >= 0m && l.Free <= l.OnHand, Json(l)));
                Assert.Equal(Math.Max(0m, ask.Request.ExpectedQuantity - ask.Request.ConsumedQuantity), ask.Request.Open);
                if (ask.Request.Trigger != ReserveMaterialTrigger.Change)
                {
                    Assert.Empty(ask.Request.Held);
                }
            }
        }

        Assert.True(asks >= 100, $"Only {asks} requests were gathered.");
    }

    [Fact]
    public void RDN201_under_every_provider_and_sequence_reserved_stays_within_on_hand_in_total_and_per_lot()
    {
        // [INVARIANT] RDN201, second half (I-M8), with random bindings to valid and invalid providers.
        for (var seed = 1; seed <= Worlds; seed++)
        {
            var (kernel, _) = Fresh();
            ReservationWorlds.Play(kernel, seed, bindings: true, observe: step =>
            {
                var violations = ReservationWorlds.StockViolations(kernel).ToArray();
                Assert.True(violations.Length == 0, $"Seed {seed}, command {step.Index} ({ContractNameAttribute.Of(step.Command.GetType())}): {string.Join("; ", violations)}");
            });
        }
    }

    // ==== RDN202 ==============================================================================================================

    [Fact]
    public void RDN202_a_release_reopen_or_change_of_one_order_never_touches_another_orders_reservation_and_a_raise_never_lowers_a_lot()
    {
        // [INVARIANT] RDN202
        var raisesChecked = 0;
        for (var seed = 1; seed <= Worlds; seed++)
        {
            var (kernel, _) = Fresh();
            var held = new Dictionary<(string Order, int Line), IReadOnlyList<LotReservation>>();
            ReservationWorlds.Play(kernel, seed, bindings: true, observe: step =>
            {
                var changed = step.Result.Events.Select(e => e.Event).OfType<StockReservationChanged>().ToArray();
                if (step.Result.Committed && ReservationWorlds.AsksRule(step.Command))
                {
                    var order = step.Command switch
                    {
                        ReleaseProductionOrder r => r.OrderNo,
                        ReopenProductionOrder r => r.OrderNo,
                        ChangeProductionOrder c => c.OrderNo,
                        _ => throw new InvalidOperationException(),
                    };
                    Assert.All(changed, c => Assert.Equal(order, c.OrderNo));
                    Assert.All(step.Result.Events.Select(e => e.Event).OfType<ProductionMaterialReserved>(), e => Assert.Equal(order, e.OrderNo));

                    if (step.Command is ChangeProductionOrder)
                    {
                        var state = kernel.State<ProductionOrderState>(ProductionStreams.Order(Company, order))!;
                        foreach (var c in changed)
                        {
                            var before = held.GetValueOrDefault((c.OrderNo, c.ComponentLineNo)) ?? [];
                            var line = state.Components.Single(l => l.LineNo == c.ComponentLineNo);
                            var open = Math.Max(0m, line.ExpectedQuantity - line.ConsumedQuantity);
                            if (before.Sum(l => l.Quantity) < open)
                            {
                                // The raise branch asked the rule: no lot may end below what the line held.
                                raisesChecked++;
                                foreach (var lot in before)
                                {
                                    var after = c.Lots.Where(l => l.Lot == lot.Lot).Sum(l => l.Quantity);
                                    Assert.True(after >= lot.Quantity, $"Seed {seed}, command {step.Index}: lot {lot.Lot ?? "*"} of {c.OrderNo}/{c.ComponentLineNo} fell from {lot.Quantity} to {after}.");
                                }
                            }
                        }
                    }
                }

                foreach (var c in changed)
                {
                    held[(c.OrderNo, c.ComponentLineNo)] = c.Lots;
                }
            });
        }

        Assert.True(raisesChecked >= 10, $"Only {raisesChecked} raising changes were checked.");
    }

    // ==== RDN210, RDN211, RDN214 ==============================================================================================

    [Fact]
    public void RDN210_211_214_markers_are_derived_reads_are_recorded_and_every_command_commits_or_is_refused_with_a_known_code()
    {
        // [INVARIANT] RDN210 (the binding and toy.priority's record are in the read set of every command that asked),
        // RDN211 (rule is R exactly when the rule was asked and the binding named R, not built-in) and RDN214 (no exception;
        // a kernel code on an asking command is one of the three rule refusals).
        var marked = 0;
        for (var seed = 1; seed <= Worlds; seed++)
        {
            var (kernel, spy) = Fresh();
            var binding = RuleBindings.BuiltIn;
            ReservationWorlds.Play(kernel, seed, bindings: true, observe: step =>
            {
                if (step.Command is SetRuleBinding set && step.Result.Committed)
                {
                    binding = set.Provider;
                    spy.Reset();
                    return;
                }

                var asked = spy.Asks;
                spy.Reset();
                foreach (var error in step.Result.Errors.Where(e => e.Code.StartsWith("kernel.", StringComparison.Ordinal)))
                {
                    Assert.True(ReservationWorlds.AsksRule(step.Command) && RuleCodes.Contains(error.Code), $"Seed {seed}, command {step.Index}: {Json(step.Result.Errors)}");
                }

                if (!step.Result.Committed)
                {
                    return;
                }

                var askedRule = ReadsBinding(step.Result, Company);
                var expected = askedRule && binding != RuleBindings.BuiltIn ? binding : null;
                foreach (var e in step.Result.Events.Select(e => e.Event).OfType<ProductionMaterialReserved>())
                {
                    Assert.Equal(expected, PendingReservation.RuleOf(e));
                    marked += expected is null ? 0 : 1;
                }

                if (!ReservationWorlds.AsksRule(step.Command))
                {
                    Assert.False(askedRule, $"Seed {seed}, command {step.Index} ({ContractNameAttribute.Of(step.Command.GetType())}) read the binding.");
                }

                foreach (var ask in asked.Where(a => a.Provider == ReservationToys.Priority))
                {
                    Assert.Contains(step.Result.Steps.SelectMany(s => s.Reads), r => r.Stream == ReservationToys.PriorityOf(Company, ask.Request.OrderNo));
                }
            });
        }

        Assert.True(marked >= 20, $"Only {marked} marked reservations.");
    }

    // ==== RDN212 ==============================================================================================================

    [Fact]
    public void RDN212_simulating_every_command_gives_what_execute_commits_and_writes_nothing()
    {
        // [INVARIANT] RDN212, first half (Play compares each simulation with its execution, read set included).
        for (var seed = 1; seed <= 20; seed++)
        {
            var (kernel, _) = Fresh();
            ReservationWorlds.Play(kernel, seed, bindings: true, simulate: true);
        }
    }

    [Fact]
    public void RDN212_re_simulating_each_committed_asking_command_at_its_read_versions_gives_the_same_decision()
    {
        // [INVARIANT] RDN212, second half. The state at a command's read versions is the state just before it (one writer):
        // a twin world played up to the command's index is that state.
        for (var seed = 1; seed <= 10; seed++)
        {
            var (kernel, _) = Fresh();
            var steps = ReservationWorlds.Play(kernel, seed, bindings: true);
            foreach (var step in steps.Where(s => s.Result.Committed && ReservationWorlds.AsksRule(s.Command)).Take(3))
            {
                var (twin, _) = Fresh();
                // The twin plays the same seed up to just before the command: the state the command read.
                ReservationWorlds.Play(twin, seed, bindings: true, stopBefore: step.Index);

                var decided = Assert.Single(kernel.Audit, a => a.CommandId == step.Command.CommandId).Command;
                var again = twin.Simulate(TestContexts.Default, CommandPlan.Of(decided));

                Assert.True(again.Succeeded, $"Seed {seed}, command {step.Index}: {Json(again.Errors)}");
                Assert.Equal(
                    Json(step.Result.Events.Select(e => new { stream = e.Stream.ToString(), e.Event })),
                    Json(again.Events.Select(e => new { stream = e.Stream.ToString(), e.Event })));
                Assert.Equal(
                    Emitted<ProductionMaterialReserved>(step.Result).Select(PendingReservation.RuleOf),
                    Emitted<ProductionMaterialReserved>(again).Select(PendingReservation.RuleOf));
            }
        }
    }

    // ==== RDN213 ==============================================================================================================

    [Fact]
    public void RDN213_bindings_and_provider_records_in_company_A_never_change_company_Bs_reservations()
    {
        // [INVARIANT] RDN213: B's world gives the same records whether or not A ran a bound world first.
        for (var seed = 1; seed <= 10; seed++)
        {
            var spy = new ReservationSpy();
            var both = ReservationWorlds.FreshTwo(ModulesWith(spy));
            ReservationWorlds.Play(both, seed, bindings: true);
            spy.Reset();
            var inB = ReservationWorlds.Play(both, seed + 1000, company: CompanyB, context: InB);
            Assert.Equal(0, spy.AllCalls);

            var alone = ReservationWorlds.FreshTwo(ModulesWith(new ReservationSpy()));
            var reference = ReservationWorlds.Play(alone, seed + 1000, company: CompanyB, context: InB);

            Assert.Equal(reference.Select(Rdn200GoldenTests.Record), inB.Select(Rdn200GoldenTests.Record));
        }
    }
}
