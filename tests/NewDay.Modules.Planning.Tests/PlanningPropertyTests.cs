using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningHistory;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// The invariants of docs/specs/planning.md ("Invariants", MRP42) over random histories: the same state gives the same
/// plan and basis (live, replayed, and whatever order commutative commands came in); conservation per demand; no lot,
/// serial or receipt given out beyond what it has; a proposal's quantity is what it serves plus its excess. The
/// PostgreSQL form is <see cref="PlanningPostgresTests"/>.
/// </summary>
public sealed class PlanningPropertyTests
{
    private const long Iterations = 100;

    internal static readonly string[][] Reads = [[Fg1, Fg2], [Sub], [Raw1, Raw3]];

    internal static InMemoryKernel HistoryKernel(int seed, out HistoryModel model)
    {
        var k = BaseKernel(HistoryMasterData());
        model = RunAsync(seed, c => Task.FromResult(k.Execute(TestContexts.Default, CommandPlan.Of(c)))).GetAwaiter().GetResult();
        return k;
    }

    /// <summary>
    /// No lot (or untracked stock) gives more than it has on hand, and no receipt more than its outstanding quantity; a
    /// closed, cancelled or unknown order gives nothing. <see cref="PlanningKit.AssertConsistent"/> has already checked
    /// conservation per row and per proposal.
    /// </summary>
    internal static void AssertWithinSupply(Plan plan, HistoryModel model)
    {
        var parts = plan.Rows.SelectMany(r => Arr(r, "coverage").Select(p => (Item: Txt(r, "itemNo"), Part: p))).ToList();

        foreach (var lot in parts.Where(x => Txt(x.Part, "source") is "stock" or "reserved")
                     .GroupBy(x => Opt(x.Part, "lot") ?? (x.Item == Raw3 ? "" : "#" + x.Item), StringComparer.Ordinal))
        {
            var given = lot.Sum(x => Num(x.Part, "quantity"));
            var onHand = model.OnHand.GetValueOrDefault(lot.Key);
            Assert.True(given <= onHand, $"Lot '{lot.Key}' gives {N(given)} but has {N(onHand)} on hand.\n{string.Join("\n", plan.AllRows)}");
        }

        foreach (var order in parts.Where(x => Txt(x.Part, "source") == "incoming").GroupBy(x => Opt(x.Part, "orderNo") ?? "", StringComparer.Ordinal))
        {
            var given = order.Sum(x => Num(x.Part, "quantity"));
            if (model.PurchaseLines.TryGetValue(order.Key, out var line))
            {
                Assert.True(line.Open, $"{order.Key} is closed or cancelled but gives {N(given)}.");
                Assert.True(given <= line.Quantity - line.Received, $"{order.Key} gives {N(given)} of {N(line.Quantity - line.Received)} outstanding.");
            }
            else if (model.Outputs.TryGetValue(order.Key, out var output))
            {
                Assert.True(output.Open, $"{order.Key} is cancelled but gives {N(given)}.");
                Assert.True(given <= output.Quantity, $"{order.Key} gives {N(given)} of {N(output.Quantity)} planned.");
            }
            else
            {
                Assert.Fail($"An incoming part names {order.Key}, which the history never made.");
            }
        }

        foreach (var proposal in plan.Proposals)
        {
            Assert.True(Num(proposal, "quantity") > 0m, $"An empty proposal: {ProposalText(proposal)}");
        }
    }

    [Fact]
    public void MRP42_random_histories_plan_the_same_live_and_replayed_and_keep_every_invariant()
    {
        // [SCENARIO] MRP42 (in memory; the PostgreSQL kernel is PlanningPostgresTests).
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var k = HistoryKernel(seed, out var model);
                Assert.True(model.Committed > 0, $"Seed {seed}: no command of the history committed.");
                var replayed = k.Replay();
                foreach (var items in Reads)
                {
                    var live = PlanAsync(k, string.Join(',', items)).GetAwaiter().GetResult();
                    var again = PlanAsync(replayed, string.Join(',', items)).GetAwaiter().GetResult();
                    Assert.Equal(live.Basis, again.Basis);
                    Assert.Equal(live.Whole(), again.Whole());
                    AssertWithinSupply(live, model);
                }
            },
            iter: Iterations);
    }

    [Fact]
    public async Task MRP42_the_scope_levels_are_the_longest_paths()
    {
        // RAW1 is used by FG2 (level 1) and by SUB (level 2): its level is 2.
        var k = BaseKernel(HistoryMasterData());

        var plan = await PlanAsync(k, $"{Fg1},{Fg2}");

        Assert.Equal(["FG1 0", "FG2 0", "RAW1 2", "RAW2 2", "RAW3 1", "SUB 1"], plan.Scope.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void MRP42_the_same_state_reached_through_commutative_commands_in_any_order_gives_the_same_plan_and_basis()
    {
        // "Same state, same plan": parameters, sourcing and lot receipts of different streams commute; the sales and
        // production orders after them come in a fixed order (their numbers depend on it).
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var random = new Random(seed);
                Command[] commuting =
                [
                    .. HistoryMasterData().Where(c => c is SetItemPlanningParameters or SetSourcing),
                    StockIn(Dec(2), Plant, new StockReceiptLine(Raw1, random.Next(1, 30), 5.00m, Lot: "L-A", LotExpiry: Dec(20))),
                    StockIn(Dec(2), Plant, new StockReceiptLine(Raw1, random.Next(1, 30), 5.00m, Lot: "L-B")),
                    StockIn(Dec(2), Plant, new StockReceiptLine(Raw2, random.Next(1, 30), 5.00m, Lot: "L-C")),
                    StockIn(Dec(2), Plant, RLine(Raw3, random.Next(1, 30), 2.00m)),
                    StockIn(Dec(2), Plant, RLine(Raw3, random.Next(1, 30), 2.00m)),
                ];
                var master = HistoryMasterData().Where(c => c is not SetItemPlanningParameters and not SetSourcing).ToArray();
                var tail = new (string Item, int Quantity, int Day)[] { (Fg1, random.Next(1, 9), random.Next(5, 40)), (Fg2, random.Next(1, 9), random.Next(5, 40)), (Sub, random.Next(1, 9), random.Next(5, 40)) };

                string? basis = null;
                string? whole = null;
                for (var order = 0; order < 3; order++)
                {
                    var shuffled = commuting.OrderBy(_ => random.Next()).ToArray();
                    var k = BaseKernel([.. master, .. shuffled]);
                    foreach (var (item, quantity, day) in tail)
                    {
                        ReleasedSale(k, item, quantity, Dec(1).AddDays(day));
                    }

                    var plan = PlanAsync(k, $"{Fg1},{Fg2}").GetAwaiter().GetResult();
                    basis ??= plan.Basis;
                    whole ??= plan.Whole();
                    Assert.Equal(basis, plan.Basis);
                    Assert.Equal(whole, plan.Whole());
                }
            },
            iter: 8);
    }

    [Fact]
    public async Task MRP42_a_read_writes_nothing()
    {
        // "No writes": reading both queries leaves the log, the journal and every state as they were.
        var k = HistoryKernel(42, out _);
        var log = k.Log.Count;
        var journal = k.Journal.Count;
        var streams = k.Streams().ToDictionary(s => s.Key.ToString(), s => s.Value.Version, StringComparer.Ordinal);

        await PlanAsync(k, $"{Fg1},{Fg2}");
        await QueryAllAsync(k, PlanningReadNames.Requirements, Filters($"{Fg1},{Fg2}", AsOf));
        await QueryAllAsync(k, PlanningReadNames.Proposals, Filters($"{Fg1},{Fg2}", AsOf));

        Assert.Equal(log, k.Log.Count);
        Assert.Equal(journal, k.Journal.Count);
        Assert.Equal(streams, k.Streams().ToDictionary(s => s.Key.ToString(), s => s.Value.Version, StringComparer.Ordinal));
    }

    [Fact]
    public void MRP42_the_queries_return_exactly_the_plans_rows_and_proposals_in_order()
    {
        // The two queries page over the plan: every row and proposal once, in the plan's order, whatever the page size.
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var k = HistoryKernel(seed, out _);
                var plan = PlanAsync(k, $"{Fg1},{Fg2}").GetAwaiter().GetResult();
                var limit = (seed % 7) + 1;
                var (rows, _) = QueryAllAsync(k, PlanningReadNames.Requirements, Filters($"{Fg1},{Fg2}", AsOf), limit).GetAwaiter().GetResult();
                var (proposals, _) = QueryAllAsync(k, PlanningReadNames.Proposals, Filters($"{Fg1},{Fg2}", AsOf), limit).GetAwaiter().GetResult();
                Assert.Equal(plan.AllRows, rows.Select(RowText));
                Assert.Equal(plan.AllProposals, proposals.Select(ProposalText));
            },
            iter: 8);
    }
}
