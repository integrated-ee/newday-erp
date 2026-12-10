using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Planning.Tests.Proposals;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.DraftOrderKit;
using static NewDay.Modules.Planning.Tests.PlanningHistory;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// MRP107 (docs/specs/planning.md <i>C1</i>, #610) over MRP42's random histories with drafts created by acceptances and by
/// hand, and random <c>joinDraftOrders</c> and windows: (1) with every <c>joinDraftOrders</c> false the plan equals the plan
/// without C1; (2) a change proposal always names a draft an acceptance created, at the version read, with quantity &gt;
/// <c>quantityBefore</c> = the order's (line's) quantity; (3) after accepting every proposal, a second read at the same
/// <c>asOf</c> proposes nothing for the requirements the first covered.
/// <para>
/// The oracle of (1) is the same history with every draft made by hand: before C1 a draft's origin never mattered (no
/// read trusts <c>sourceRef</c>), and C1 only changes drafts an acceptance created, so the two plans must be equal row
/// for row and proposal for proposal. Case counts are modest: each case builds a kernel and runs a history.
/// </para>
/// </summary>
public sealed class DraftOrderPropertyTests
{
    private const long Cases = 30;

    private static readonly string[] Planned = [Fg1, Fg2, Sub, Raw1];

    /// <summary>Coverage counters (a property whose cases never reach the interesting path proves nothing).</summary>
    private static int acceptanceDrafts;
    private static int acceptedSets;
    private static int checkedRows;
    private static int changeProposals;

    /// <summary>One draft of a case: production of FG1/FG2/SUB (alternative 1) or a purchase of RAW1 from V1 at 4.00 EUR.</summary>
    private sealed record DraftSpec(bool Production, string Item, decimal Quantity, DateOnly Start, DateOnly Due, bool ByAcceptance);

    private static List<DraftSpec> DraftsOf(int seed)
    {
        var random = new Random(unchecked(seed * 31 + 610));
        var drafts = new List<DraftSpec>();
        for (var i = random.Next(1, 5); i > 0; i--)
        {
            var production = random.Next(3) != 0;
            var item = production ? new[] { Fg1, Fg2, Sub }[random.Next(3)] : Raw1;
            var start = Dec(7).AddDays(random.Next(0, 30));
            drafts.Add(new DraftSpec(production, item, random.Next(1, 10), start, start.AddDays(random.Next(0, 4)), random.Next(4) != 0));
        }

        return drafts;
    }

    /// <summary>Per planned item: (joinDraftOrders, batchWindowDays), drawn from the seed; <paramref name="joins"/> false forces every flag off.</summary>
    private static Dictionary<string, (bool Join, int Window)> ParametersOf(int seed, bool joins)
    {
        var random = new Random(unchecked(seed * 17 + 107));
        return Planned.ToDictionary(i => i, _ => (joins && random.Next(2) == 0, random.Next(0, 11)), StringComparer.Ordinal);
    }

    private static SetItemPlanningParameters ParamsOf(string item, bool join, int window) => (item switch
    {
        Fg1 => Params(Fg1, PlanningReplenishment.Production, lead: 1, window: window),
        Fg2 => Params(Fg2, PlanningReplenishment.Production, lead: 2, window: window),
        Sub => Params(Sub, PlanningReplenishment.Production, lead: 1, window: window),
        _ => Params(Raw1, PlanningReplenishment.Purchase, lead: 5, window: window),
    }) with { JoinDraftOrders = join };

    private static bool Commits(InMemoryKernel k, Command command) =>
        k.Execute(TestContexts.Default, CommandPlan.Of(command)) is { Committed: true, Succeeded: true };

    /// <summary>
    /// The case's world: MRP42's history of <paramref name="seed"/>, then the drafts (by acceptance unless
    /// <paramref name="allByHand"/>; an acceptance that is refused falls back to the same draft by hand, so both worlds
    /// stay aligned), then the parameters. Returns the order numbers an acceptance created.
    /// </summary>
    private static (InMemoryKernel Kernel, HashSet<string> Accepted) World(int seed, bool allByHand, bool joins)
    {
        var k = BaseKernel(HistoryMasterData());
        RunAsync(seed, c => Task.FromResult(k.Execute(TestContexts.Default, CommandPlan.Of(c)))).GetAwaiter().GetResult();
        var accepted = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var draft in DraftsOf(seed))
        {
            index++;
            if (draft.ByAcceptance && !allByHand)
            {
                var proposal = draft.Production
                    ? ProposalKit.Production("P-1", draft.Item, "1", draft.Start, draft.Due, quantity: draft.Quantity)
                    : ProposalKit.Purchase("P-1", Raw1, V1, draft.Quantity, draft.Start, draft.Due, 4.00m, "EUR");
                var setId = $"D{index}";
                if (Commits(k, ProposalKit.Save([proposal], setId: setId)))
                {
                    var result = k.Execute(TestContexts.Default, CommandPlan.Of(new AcceptProposals(Id(), setId)));
                    if (result is { Committed: true, Succeeded: true })
                    {
                        accepted.Add(Assert.Single(result.Numbers, n => n.Series == (draft.Production ? MoSeries : "PO")).Value);
                        Interlocked.Increment(ref acceptanceDrafts);
                        continue;
                    }
                }
            }

            _ = draft.Production
                ? Commits(k, new CreateProductionOrder(Id(), draft.Item, Plant, draft.Start, draft.Quantity, DueDate: draft.Due))
                : Commits(k, Po(V1, draft.Start, Plant, PoLine(Raw1, draft.Quantity, 4.00m) with { ExpectedDate = draft.Due }));
        }

        // Demand just after each draft (the same in every world of the seed): a released sale of the draft's item requested
        // 0–3 days after its due date and larger than it, so a draft inside the item's window can be joined (part 2 would
        // otherwise rarely see a change proposal).
        var demand = new Random(unchecked(seed * 13 + 1107));
        foreach (var draft in DraftsOf(seed))
        {
            var sale = k.Execute(TestContexts.Default, CommandPlan.Of(new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(draft.Item, draft.Quantity + demand.Next(5, 20), 10.00m)], RequestedDate: draft.Due.AddDays(demand.Next(0, 4)))));
            if (sale is { Committed: true, Succeeded: true })
            {
                Commits(k, new ReleaseSalesOrder(Id(), Assert.Single(sale.Numbers, n => n.Series == "SO").Value));
            }
        }

        foreach (var (item, (join, window)) in ParametersOf(seed, joins))
        {
            Run(k, ParamsOf(item, join, window));
        }

        return (k, accepted);
    }

    private static Plan Read(InMemoryKernel k, string[] items) => ReadAsync(k, string.Join(',', items)).GetAwaiter().GetResult();

    [Fact]
    public void MRP107_with_every_joinDraftOrders_false_the_plan_equals_the_plan_without_C1()
    {
        // [SCENARIO] MRP107 (1).
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var (withAcceptances, _) = World(seed, allByHand: false, joins: false);
                var (byHand, _) = World(seed, allByHand: true, joins: false);
                foreach (var items in PlanningPropertyTests.Reads)
                {
                    var plan = Read(withAcceptances, items);
                    var oracle = Read(byHand, items);
                    Assert.Equal(oracle.Whole(), plan.Whole());
                    Assert.All(plan.Proposals, p => Assert.Equal("-", ChangeText(p)));
                }
            },
            iter: Cases);
    }

    [Fact]
    public void MRP107_change_proposals_name_acceptance_drafts_at_the_version_read_and_after_accepting_all_nothing_more_is_proposed()
    {
        // [SCENARIO] MRP107 (2) and (3).
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var (k, accepted) = World(seed, allByHand: false, joins: true);
                foreach (var items in PlanningPropertyTests.Reads)
                {
                    AssertChangeProposals(k, Read(k, items), accepted, seed);
                }

                AssertNothingMoreAfterAccepting(k, PlanningPropertyTests.Reads[0], seed);
            },
            iter: Cases);

        Assert.True(acceptanceDrafts > 0 && acceptedSets > 0 && checkedRows > 0, $"The cases never reached the property: {acceptanceDrafts} acceptance drafts, {acceptedSets} sets accepted, {checkedRows} rows checked.");
        Assert.True(changeProposals > 0, "The cases never produced a change proposal: part (2) checked nothing.");
    }

    private static void AssertChangeProposals(InMemoryKernel k, Plan plan, HashSet<string> accepted, int seed)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in plan.Proposals.Where(p => Opt(p, "changesOrder") is not null))
        {
            var text = $"Seed {seed}: {ProposalText(p)} | {ChangeText(p)}";
            var order = Opt(p, "changesOrder")!;
            Interlocked.Increment(ref changeProposals);
            Assert.True(accepted.Contains(order), $"{text}: {order} was not created by an acceptance.");
            var before = NumOpt(p, "quantityBefore") ?? throw new Xunit.Sdk.XunitException($"{text}: no quantityBefore.");
            var version = NumOpt(p, "orderVersion") ?? throw new Xunit.Sdk.XunitException($"{text}: no orderVersion.");
            Assert.True(Num(p, "quantity") > before, $"{text}: quantity ≤ quantityBefore.");
            if (Txt(p, "kind") == "production")
            {
                var state = Order(k, order) ?? throw new Xunit.Sdk.XunitException($"{text}: no order.");
                Assert.Null(NumOpt(p, "changesLine"));
                Assert.Equal((ProductionOrderStatus.Draft, (decimal)ProductionVersion(k, order), state.Quantity), (state.Status, version, before));
                Assert.Equal(state.ItemNo, Txt(p, "itemNo"));
                Assert.True(changed.Add(order), $"{text}: {order} is changed twice by one read.");
            }
            else
            {
                var state = PurchaseOrder(k, order);
                var line = (int)(NumOpt(p, "changesLine") ?? throw new Xunit.Sdk.XunitException($"{text}: no changesLine."));
                Assert.Equal((NewDay.Modules.Orders.PurchaseOrderStatus.Draft, (decimal)state.Version, state.Line(line)!.Line.Quantity), (state.Status, version, before));
                Assert.Equal(state.Line(line)!.Line.ItemNo, Txt(p, "itemNo"));
                Assert.True(changed.Add($"{order}/{line}"), $"{text}: {order}/{line} is changed twice by one read.");
            }
        }
    }

    private static void AssertNothingMoreAfterAccepting(InMemoryKernel k, string[] items, int seed)
    {
        var first = Read(k, items);
        if (first.Proposals.Length == 0 || first.Proposals.All(p => Txt(p, "kind") == "purchase" && Opt(p, "vendorId") is null))
        {
            return;
        }

        var (save, _) = SaveFromReadC1Async(k, "ALL", string.Join(',', items)).GetAwaiter().GetResult();
        var saved = k.Execute(TestContexts.Default, CommandPlan.Of(save));
        Assert.True(saved is { Committed: true, Succeeded: true }, $"Seed {seed}: saving the read's proposals was refused: {Json(saved.Errors)}\n{string.Join("\n", WithChanges(first))}");
        var skipped = saved.Events.Select(e => e.Event).OfType<ProposalsSaved>().Single().Skipped.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var acceptedResult = k.Execute(TestContexts.Default, CommandPlan.Of(new AcceptProposals(Id(), "ALL")));
        Assert.True(acceptedResult is { Committed: true, Succeeded: true }, $"Seed {seed}: accepting every proposal was refused: {Json(acceptedResult.Errors)}\n{string.Join("\n", WithChanges(first))}");

        Interlocked.Increment(ref acceptedSets);
        var second = Read(k, items);

        static string Key(JsonObject r) => $"{Txt(r, "itemNo")} {Txt(r, "kind")} {Opt(r, "document") ?? "-"}";
        var again = second.Rows.GroupBy(Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var row in first.Rows.Where(r => Txt(r, "kind") != "planned-component"))
        {
            var proposed = Arr(row, "coverage").Where(p => Txt(p, "source") == "proposed").ToArray();
            if (proposed.Length == 0 || proposed.Any(p => skipped.Contains(Opt(p, "proposalId") ?? "")) || !again.TryGetValue(Key(row), out var later))
            {
                continue;
            }

            Interlocked.Increment(ref checkedRows);
            Assert.True(
                Num(later, "proposed") == 0m && Num(later, "uncovered") == 0m,
                $"Seed {seed}: {RowText(row)} was covered by the first read's proposals, but after accepting them the second read gives {RowText(later)}.\nFirst: {string.Join("\n", WithChanges(first))}\nSecond: {string.Join("\n", WithChanges(second))}");
        }
    }
}
