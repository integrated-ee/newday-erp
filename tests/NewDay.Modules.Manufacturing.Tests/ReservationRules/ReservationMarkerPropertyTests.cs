using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReservationRules.ReservationKit;
using Web = NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// The #626 amendment's data rule (Model §4, "The data (#626)") as a property on <see cref="ReservationWorlds"/> with random
/// bindings, valid and invalid: after every command, each reservation line's <c>Rule</c> is the <c>rule</c> of the line's last
/// <c>production.material-reserved</c>, and null once <c>production.release-reservation</c>, close or cancel removed the line;
/// the record's <c>reservedByRule</c> equals it; replaying the log rebuilds the same lines.
/// </summary>
public sealed class ReservationMarkerPropertyTests
{
    private const int Worlds = 40;

    private static InMemoryKernel Fresh() => ReservationWorlds.Fresh(ModulesWith(new ReservationSpy()));

    /// <summary>Every order of company A with its state.</summary>
    private static IEnumerable<(string OrderNo, ProductionOrderState State)> Orders(InMemoryKernel kernel) =>
        kernel.Streams()
            .Where(s => s.Key.Category == ProductionStreams.OrderCategory && s.Value.State is ProductionOrderState)
            .Select(s => (Stream: s.Key, State: (ProductionOrderState)s.Value.State!))
            .Where(o => o.Stream == ProductionStreams.Order(Company, o.State.No))
            .Select(o => (o.State.No, o.State));

    /// <summary>
    /// The model of the fold: for every committed step, each <c>production.material-reserved</c> sets its line's marker to its
    /// rule; <c>production.release-reservation</c> clears its line; close and cancel clear every line of the order.
    /// </summary>
    private static void Apply(WorldStep step, Dictionary<(string Order, int Line), string?> expected)
    {
        if (!step.Result.Committed)
        {
            return;
        }

        foreach (var reserved in Emitted<ProductionMaterialReserved>(step.Result))
        {
            expected[(reserved.OrderNo, reserved.ComponentLineNo)] = PendingReservation.RuleOf(reserved);
        }

        switch (step.Command)
        {
            case ReleaseProductionReservation release:
                expected[(release.OrderNo, release.ComponentLineNo)] = null;
                break;
            case CloseProductionOrder close:
                Clear(expected, close.OrderNo);
                break;
            case CancelProductionOrder cancel:
                Clear(expected, cancel.OrderNo);
                break;
        }
    }

    private static void Clear(Dictionary<(string Order, int Line), string?> expected, string orderNo)
    {
        foreach (var key in expected.Keys.Where(k => k.Order == orderNo).ToArray())
        {
            expected[key] = null;
        }
    }

    [Fact]
    public void Every_reservation_lines_Rule_is_the_rule_of_its_last_reservation_event_after_every_command()
    {
        // [INVARIANT] Model §4 "The data (#626)": the marker follows the line's last reservation event.
        var marked = 0;
        for (var seed = 1; seed <= Worlds; seed++)
        {
            var kernel = Fresh();
            var expected = new Dictionary<(string Order, int Line), string?>();
            ReservationWorlds.Play(kernel, seed, bindings: true, observe: step =>
            {
                Apply(step, expected);
                foreach (var (orderNo, state) in Orders(kernel))
                {
                    foreach (var component in state.Components)
                    {
                        var want = expected.GetValueOrDefault((orderNo, component.LineNo));
                        var actual = state.Reservations.LastOrDefault(l => l.ComponentLineNo == component.LineNo)?.Rule;
                        Assert.True(
                            want == actual,
                            $"Seed {seed}, command {step.Index} ({ContractNameAttribute.Of(step.Command.GetType())}): {orderNo} line {component.LineNo} Rule {actual ?? "null"}, expected {want ?? "null"}.");
                        if (actual is not null)
                        {
                            marked++;
                        }
                    }
                }
            });
        }

        Assert.True(marked >= 50, $"Only {marked} marked line observations: the worlds must exercise bound providers.");
    }

    [Fact]
    public void Without_a_binding_no_reservation_line_ever_carries_a_Rule()
    {
        // [INVARIANT] RDN3 / RDN16b B: an unbound company never marks a line.
        for (var seed = 1; seed <= Worlds; seed++)
        {
            var kernel = ReservationWorlds.Fresh();
            ReservationWorlds.Play(kernel, seed, observe: step =>
            {
                foreach (var (orderNo, state) in Orders(kernel))
                {
                    Assert.True(
                        state.Reservations.All(l => l.Rule is null),
                        $"Seed {seed}, command {step.Index}: {orderNo} has a marked line {Json(state.Reservations)}.");
                }
            });
        }
    }

    [Fact]
    public async Task The_record_shows_the_states_Rule_and_replaying_the_log_rebuilds_the_same_lines()
    {
        // [INVARIANT] Replaying events rebuilds identical state (CLAUDE.md); the production-order record's reservedByRule is the
        // line's Rule (Model §4).
        var compared = 0;
        for (var seed = 1; seed <= Worlds; seed++)
        {
            var kernel = Fresh();
            ReservationWorlds.Play(kernel, seed, bindings: true);
            var replayed = kernel.Replay();

            foreach (var (orderNo, state) in Orders(kernel))
            {
                var again = replayed.State<ProductionOrderState>(ProductionStreams.Order(Company, orderNo))!;
                Assert.True(Json(state.Reservations) == Json(again.Reservations), $"Seed {seed}: {orderNo} replays to {Json(again.Reservations)}, not {Json(state.Reservations)}.");

                var record = await Web.RecordAsync(kernel, "production-order", orderNo, new DateOnly(2026, 12, 31));
                foreach (var line in Web.Arr(record, "components"))
                {
                    var lineNo = (int)Web.Num(line, "lineNo");
                    var rule = state.Reservations.LastOrDefault(l => l.ComponentLineNo == lineNo)?.Rule;
                    Assert.True(rule == Web.Opt(line, "reservedByRule"), $"Seed {seed}: {orderNo} line {lineNo} shows {Web.Opt(line, "reservedByRule") ?? "null"}, the state has {rule ?? "null"}.");
                    compared++;
                }
            }
        }

        Assert.True(compared >= 100, $"Only {compared} lines compared.");
    }
}
