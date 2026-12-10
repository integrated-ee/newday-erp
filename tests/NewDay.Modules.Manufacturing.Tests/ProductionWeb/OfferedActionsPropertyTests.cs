using System.Globalization;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// PW23 and the invariants "What a record offers, its status allows" and "What a posting offers, its order allows"
/// (production-web.md, orchestrator ruling M2). Random histories of creations, releases, postings, reversals, closes,
/// reopens, cancellations, reservations, progress reports and stopped workers; at checkpoints, for every
/// <c>production-order</c> and <c>production-posting</c> record and every action it offers by its conditions, the command
/// is built from the action's prefill over the record's values (as the web's <c>prefillFor</c>), the fields the prefill
/// leaves empty are completed with valid values (a quantity of 1, an existing lot, a component line, a reason through the
/// default context), and the command is simulated. It must never be refused with a status code, and never with a kernel
/// code (an unreadable or incomplete command), so a refusal for a missing field cannot hide a status mismatch: the
/// simulation either succeeds or is refused by a later business rule (stock, over-output, nothing to change, …).
/// A scripted history that reaches every action runs first, so the coverage check does not depend on the seed (as R9 in
/// M1/StandardValuationWideTests).
/// </summary>
public sealed class OfferedActionsPropertyTests
{
    /// <summary>The status refusals of ProductionOrders and ProductionPostings that the hidden flags mirror.</summary>
    private static readonly HashSet<string> StatusCodes = new(StringComparer.Ordinal)
    {
        "production.order-not-released", "production.order-not-draft", "production.order-closed", "production.order-not-closed",
        "production.order-has-postings", "production.progress-not-used",
    };

    private static readonly string[] OrderActions =
    [
        "Change", "Change lines", "Release", "Cancel order", "Post consumption", "Post time", "Report progress", "Post output",
        "Reserve material", "Release reservation", "Close", "Reopen", "Update cost", "Settle variances",
    ];

    private sealed class History
    {
        public List<string> Orders { get; } = [];

        public List<string> Postings { get; } = [];

        public DateOnly Date { get; set; } = Nov(2);

        public int Lots { get; set; }

        public Dictionary<string, int> Simulated { get; } = new(StringComparer.Ordinal);

        public int Committed { get; set; }
    }

    /// <summary>One step: kind 0–12, a pick among the orders or postings, a small quantity.</summary>
    private static Command? Plan(ManufacturingHarness h, History history, (int Kind, int Pick, int Qty) step)
    {
        string? Pick() => history.Orders.Count == 0 ? null : history.Orders[step.Pick % history.Orders.Count];
        var date = history.Date;
        switch (step.Kind)
        {
            case 0:
                return CreateOrder(step.Pick % 2 == 0 ? T : K, 10m, date, step.Pick % 3 == 0 ? ProductionSharing.EquivalentUnits : ProductionSharing.Planned);
            case 1 when Pick() is { } o:
                return Release(o, date);
            case 2 when Pick() is { } o:
                return Consume(o, date, Comp(1, step.Qty));
            case 3 when Pick() is { } o && Order(h.Kernel, o)?.ItemNo == T:
                return Time(o, date, Op(10, step.Qty / 2m));
            case 4 when Pick() is { } o:
                return Order(h.Kernel, o)?.ItemNo == T ? Output(o, date, 1m, lot: $"P-{++history.Lots}") : Output(o, date, 1m);
            case 5 when history.Postings.Count > 0:
                return ReversePosting(history.Postings[step.Pick % history.Postings.Count], date);
            case 6 when Pick() is { } o:
                return CloseOrder(o, date);
            case 7 when Pick() is { } o:
                return ReopenOrder(o, date);
            case 8 when Pick() is { } o:
                return new CancelProductionOrder(Id(), o);
            case 9 when Pick() is { } o:
                return new ReserveProductionMaterial(Id(), o, 1, step.Qty);
            case 10 when Pick() is { } o:
                return Progress(o, date, step.Qty / 4m);
            case 11:
                if (h.ProductionStopped)
                {
                    h.StartProduction();
                }
                else
                {
                    h.StopProduction();
                }

                return null;
            case 12:
                history.Date = date.AddDays(25) is var later && later < Feb(20) ? later : date;
                return null;
            default:
                return null;
        }
    }

    private static void Step(ManufacturingHarness h, History history, (int Kind, int Pick, int Qty) step)
    {
        if (history.Date < Feb(20))
        {
            history.Date = history.Date.AddDays(1);
        }

        var command = Plan(h, history, step);
        if (command is null)
        {
            return;
        }

        var result = h.Execute(command);
        if (!result.Committed)
        {
            Assert.All(result.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), $"{ContractNameAttribute.Of(command.GetType())} refused with {e.Code}"));
            return;
        }

        history.Committed++;
        if (result.Numbers.Any(n => n.Series == MoSeries))
        {
            history.Orders.Add(OrderNo(result));
        }

        if (result.Numbers.Any(n => n.Series == MpSeries))
        {
            history.Postings.Add(PostingNo(result));
        }
    }

    /// <summary>Completes what the prefill leaves empty with valid values, as PW23 says.</summary>
    private static void Complete(string command, JsonObject body, JsonObject record, History history)
    {
        static JsonArray Lines(JsonObject body) => body["lines"] as JsonArray ?? [];
        switch (command)
        {
            case "production.post-consumption":
                var components = Arr(record, "components");
                foreach (var line in Lines(body).OfType<JsonObject>())
                {
                    line["quantity"] = 1;
                    var no = line["componentLineNo"]?.GetValue<int>();
                    if (components.FirstOrDefault(c => c["lineNo"]?.GetValue<int>() == no) is { } c && Txt(c, "itemNo") == R && line["lot"] is null)
                    {
                        line["lot"] = "L-R2";
                    }
                }

                break;
            case "production.post-time":
                foreach (var line in Lines(body).OfType<JsonObject>())
                {
                    line["hours"] = 1;
                }

                break;
            case "production.post-output":
                foreach (var line in Lines(body).OfType<JsonObject>())
                {
                    line["quantity"] = 1;
                    if (Txt(record, "itemNo") == T)
                    {
                        line["lot"] = $"Q-{++history.Lots}";
                    }
                }

                break;
            case "production.reserve":
                body["componentLineNo"] ??= 1;
                body["quantity"] ??= 1;
                break;
            case "production.release-reservation":
                body["componentLineNo"] ??= Arr(record, "components").FirstOrDefault(c => Num(c, "reserved") > 0m)?["lineNo"]?.GetValue<int>() ?? 1;
                break;
        }
    }

    /// <summary>
    /// Every action offered on every order and posting record is simulated; none is refused for status or as an unreadable
    /// command. Returns nothing; counts the simulated action labels in <paramref name="history"/>.
    /// </summary>
    private static void CheckOffers(ManufacturingHarness h, History history)
    {
        var today = history.Date;
        foreach (var order in history.Orders)
        {
            var record = RecordAsync(h.Kernel, "production-order", order, today).GetAwaiter().GetResult();
            foreach (var action in Offered(h.Kernel, "production-order", record))
            {
                var label = action.Labels?["en"] ?? action.Command;
                var body = Prefill(action, order, record, today);
                Complete(action.Command, body, record, history);
                Simulate(h, action.Command, body, $"{order} {Txt(record, "status")} offers {label}");
                history.Simulated[label] = history.Simulated.GetValueOrDefault(label) + 1;
            }
        }

        foreach (var posting in history.Postings)
        {
            var record = RecordAsync(h.Kernel, "production-posting", posting, today).GetAwaiter().GetResult();
            foreach (var action in Offered(h.Kernel, "production-posting", record))
            {
                Simulate(h, action.Command, Prefill(action, posting, record, today), $"{posting} ({Txt(record, "orderNo")}) offers {action.Command}");
                history.Simulated["Reverse"] = history.Simulated.GetValueOrDefault("Reverse") + 1;
            }
        }
    }

    private static void Simulate(ManufacturingHarness h, string name, JsonObject body, string what)
    {
        var command = CommandFrom(h.Kernel, name, body);
        var before = ManufacturingTestData.Footprint(h.Kernel);
        var result = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, ManufacturingTestData.Footprint(h.Kernel));
        var status = result.Errors.Where(e => StatusCodes.Contains(e.Code) || e.Code.StartsWith("kernel.", StringComparison.Ordinal)).ToArray();
        Assert.True(status.Length == 0, $"{what}: {body.ToJsonString()} was refused {Json(status)} (PW23: what a record offers, its status allows).");
    }

    private static History RunHistory(IEnumerable<(int Kind, int Pick, int Qty)> steps, int checkEvery)
    {
        var h = NewHarness();
        var history = new History();
        var n = 0;
        foreach (var step in steps)
        {
            Step(h, history, step);
            if (++n % checkEvery == 0)
            {
                CheckOffers(h, history);
            }
        }

        CheckOffers(h, history);
        return history;
    }

    [Fact]
    public void PW23_a_scripted_history_offers_and_simulates_every_action_without_a_status_refusal()
    {
        // [SCENARIO] PW23 (deterministic coverage): MO-1 TABLE planned, MO-2 KIT equivalent units, MO-3 TABLE (draft, later
        // cancelled); releases, postings, a reversal, the production costing worker stopped (Update cost), December
        // (Settle variances on MO-1's November output), a close (Reopen).
        (int, int, int)[] scripted =
        [
            (0, 2, 1), (0, 3, 1), (0, 4, 1), // MO-1 T planned, MO-2 K equivalent units, MO-3 T planned
            (1, 0, 1), (1, 1, 1),           // release MO-1, MO-2 (reservations held on MO-2)
            (2, 0, 1), (3, 0, 2), (4, 0, 1), // MO-1 consumption, time, output (standard: variances)
            (10, 1, 1), (2, 1, 1),           // MO-2 progress 0.25, consumption
            (5, 2, 1),                       // reverse MO-1's output (MP-3)
            (4, 0, 1),                       // MO-1 output again
            (11, 0, 1), (2, 0, 1),           // worker stopped; MO-1 consumption → cost pending
            (12, 0, 1),                      // into December
            (6, 1, 1),                       // close MO-2
            (8, 2, 1),                       // cancel MO-3
        ];

        var history = RunHistory(scripted, checkEvery: 3);

        foreach (var label in OrderActions.Append("Reverse"))
        {
            Assert.True(history.Simulated.GetValueOrDefault(label) > 0, $"The scripted history must offer {label}: {string.Join(", ", history.Simulated.Select(p => $"{p.Key}={p.Value}"))}");
        }
    }

    [Fact]
    public void PW23_property_random_histories_never_offer_an_action_their_status_refuses()
    {
        // [SCENARIO] PW23 (property): any order history.
        var step = Gen.Select(Gen.Int[0, 12], Gen.Int[0, 99], Gen.Int[1, 3]);
        var total = new Dictionary<string, int>(StringComparer.Ordinal);

        step.Array[4, 18].Sample(
            steps =>
            {
                var history = RunHistory(steps, checkEvery: 6);
                foreach (var (label, count) in history.Simulated)
                {
                    total[label] = total.GetValueOrDefault(label) + count;
                }
            },
            iter: 25,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => s.ToString())));

        // The random samples must exercise the actions every sample reaches, or the property proves little about them. The
        // rarer ones (a close, then a reopen; a reversal) depend on the seed; the scripted history above covers every action
        // whatever the seed (erratum PW-E16).
        foreach (var label in new[] { "Change", "Change lines", "Release", "Cancel order" })
        {
            Assert.True(total.GetValueOrDefault(label) > 0, $"{label} was never offered: {string.Join(", ", total.Select(p => $"{p.Key}={p.Value}"))}");
        }
    }

    [Fact]
    public async Task PW45_a_posting_of_a_closed_order_offers_no_Reverse_and_the_palette_run_is_refused_order_closed()
    {
        // [SCENARIO] PW45 (MO-2 of G-K closed as PW35): MP-5 offers nothing (orderOpen false); the palette run is refused
        // production.order-closed with the next step production.reopen-order; after Reopen MP-5 offers Reverse.
        var h = NewHarness();
        var k = GK(h, secondOutput: false);
        h.Run(CloseOrder(k.Order, Nov(6)));

        var closed = await RecordAsync(h.Kernel, "production-posting", k.Output4, Nov(6));
        Assert.Equal(("false", "posted"), (Txt(closed, "orderOpen"), Txt(closed, "status")));
        Assert.Empty(Offered(h.Kernel, "production-posting", closed));
        var refused = Error(h.Refuse(ReversePosting(k.Output4, Nov(6))), "production.order-closed");
        Assert.Equal("production.reopen-order", refused.Suggestion?.Command);

        h.Run(ReopenOrder(k.Order, Nov(7)));
        var open = await RecordAsync(h.Kernel, "production-posting", k.Output4, Nov(7));
        Assert.Equal("true", Txt(open, "orderOpen"));
        var reverse = Assert.Single(Offered(h.Kernel, "production-posting", open));
        Assert.Equal("production.reverse-posting", reverse.Command);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $$"""{"documentNo":"{{k.Output4}}","postingDate":"2026-11-07"}"""),
            Prefill(reverse, k.Output4, open, Nov(7)).ToJsonString());
    }

    [Fact]
    public void PW45_Reverse_is_conditioned_on_orderOpen_and_hidden_once_reversed()
    {
        // Erratum PW-E5: "status = posted and orderOpen = true" with the existing action conditions: when orderOpen = "true",
        // unless reversedOn has a value (a reversed posting has reversedOn, PW42).
        var kernel = NewHarness().Kernel;
        var reverse = Assert.Single(RecordOf(kernel, "production-posting").Actions);

        Assert.Equal(("production.reverse-posting", "orderOpen", "true", "reversedOn"), (reverse.Command, reverse.WhenField, reverse.WhenEquals, reverse.UnlessField));
        Assert.Equal(new Dictionary<string, string> { ["documentNo"] = "$self", ["postingDate"] = "$today" }, reverse.Prefill);
        Assert.Equal(("Reverse", "Tühista"), (reverse.Labels!["en"], reverse.Labels["et"]));
    }
}
