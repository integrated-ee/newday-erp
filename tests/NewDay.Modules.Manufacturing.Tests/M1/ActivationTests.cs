using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md §4 "Activation and revaluation (M1)": MF35–MF40, and the property "activation revalues every
/// stream to round(Q × new) and activating the earlier version again restores every value to the cent".
/// <para>
/// MF36–MF38 stand on G-STOCK and the G-MO1 stand-in (B/PLANT 58 / 232.00, T/PLANT 10 / 674.70; see
/// <see cref="ManufacturingTestData.GMo1StandIn"/>). MF37's T entry in STD-2027 is set by hand with the spec's elements
/// (material 22.20, material-overhead 1.11, labour 24.00, machine 15.00, manufacturing-overhead 6.00 = 68.31): a roll-up on
/// 1 Dec would take ASSY at 32.00 (open question in SIGNATURES.md).
/// </para>
/// </summary>
public sealed class ActivationTests
{
    private static readonly CostElements Table2027 = new(22.20m, 1.11m, 24.00m, 15.00m, 6.00m);

    private static Command[] Version2027(params Command[] entries) => [CostVersion(Std2027, Dec(1), "Standards 2027"), .. entries];

    /// <summary>G-STOCK, the G-MO1 stand-in and STD-2027 with B 4.20 (and T by hand).</summary>
    private static InMemoryKernel Mf36Kernel() =>
        NewKernel([.. GStock(), .. GMo1StandIn(), .. Version2027(Set(Std2027, B, 4.20m), Set(Std2027, T, Table2027))]);

    /// <summary>The net amount per account of every entry with this document number.</summary>
    private static Dictionary<string, decimal> ByAccount(InMemoryKernel kernel, string documentNo) =>
        Entries(kernel, documentNo)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => l.Account)
            .Where(g => g.Sum(l => l.Amount.Amount) != 0m)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount));

    // --- MF35 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF35_activating_without_stock_makes_the_version_active_and_posts_nothing()
    {
        var kernel = MasterKernel([.. Std2026Set(), RollUp(Std2026, Tp, Ms)]);
        var journal = kernel.Journal.Count;

        foreach (var item in new[] { B, T, Tp, Ms, Nut })
        {
            var result = RunSimulated(kernel, Activate(item, Std2026, Nov(1)));

            var activated = Assert.Single(Emitted<StandardCostActivated>(result));
            Assert.Equal((item, Std2026, (string?)null, Nov(1), (string?)null), (activated.ItemNo, activated.VersionCode, activated.PreviousVersion, activated.PostingDate, activated.DocumentNo));
            Assert.Empty(activated.Revaluations);
            Assert.Empty(result.Numbers);
            Assert.Empty(result.JournalEntries);
            Assert.DoesNotContain(result.Events, e => e.Event is StockMovementPosted);

            var state = Standard(kernel, item)!;
            Assert.Equal((Std2026, (DateOnly?)Nov(1)), (state.ActiveVersion, state.ActiveFrom));
        }

        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(0L, kernel.LastSequence(Company, SvSeries));
    }

    // --- MF36 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF36_activating_a_new_standard_revalues_the_stream_with_a_value_only_movement_and_entry_SV_1()
    {
        var kernel = Mf36Kernel();
        Assert.Equal((58m, 232.00m), Position(kernel, B, Plant));

        var result = RunSimulated(kernel, Activate(B, Std2027, Dec(1)));

        var expected = Round2(58m * 4.20m) - 232.00m;
        Assert.Equal(11.60m, expected);
        Assert.Equal("SV-1", No(result, SvSeries));

        var activated = Assert.Single(Emitted<StandardCostActivated>(result));
        Assert.Equal((B, Std2027, (string?)Std2026, Dec(1), (string?)"SV-1"), (activated.ItemNo, activated.VersionCode, activated.PreviousVersion, activated.PostingDate, activated.DocumentNo));
        Assert.Equal(new[] { new StandardRevaluationLine(Plant, 58m, 232.00m, 11.60m) }, activated.Revaluations);

        var movement = Movement(kernel, B, Plant, StockVersion(kernel, B, Plant))!;
        Assert.Equal((StockMovementKind.StandardRevaluation, "SV-1", Dec(1)), (movement.Kind, movement.DocumentNo, movement.PostingDate));
        var line = Assert.Single(movement.Lines);
        Assert.Equal((0m, 11.60m, StockValuation.Revalue, (string?)Revaluation), (line.Quantity, line.Value, line.Valuation, line.OffsetAccount));

        var entry = Assert.Single(Entries(kernel, "SV-1"));
        Assert.Equal(Dec(1), entry.Entry.PostingDate);
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 11.60m, [Revaluation] = -11.60m }, ByAccount(kernel, "SV-1"));
        Assert.Equal(11.60m, entry.Entry.Lines.Where(l => l.Ledger is null && l.Stock == new StockRef(B, Plant)).Sum(l => l.Amount.Amount));

        Assert.Equal((58m, 243.60m), Position(kernel, B, Plant));
        Assert.Equal((Std2027, (DateOnly?)Dec(1)), (Standard(kernel, B)!.ActiveVersion, Standard(kernel, B)!.ActiveFrom));
        Assert.Equal(243.60m, StockBalance(kernel, InventoryAccount, B, Plant));
    }

    [Fact]
    public void MF36_every_stock_stream_of_the_item_is_revalued_and_a_zero_revaluation_is_left_out()
    {
        // B 3 moved to SHOP (PLANT 55 / 220.00, SHOP 3 / 12.00); NUT 3 at PLANT (1.00), whose STD-2027 0.333334 gives 1.00 again.
        var kernel = NewKernel(
        [
            .. GStock(), .. GMo1StandIn(),
            new PostStockTransfer(Id(), Nov(10), Plant, Shop, [new StockTransferLine(B, 3m)]),
            StockIn(Nov(10), Plant, RLine(Nut, 3m, null)),
            .. Version2027(Set(Std2027, B, 4.20m), Set(Std2027, Nut, 0.333334m)),
        ]);
        Assert.Equal((55m, 220.00m), Position(kernel, B, Plant));
        Assert.Equal((3m, 12.00m), Position(kernel, B, Shop));
        Assert.Equal((3m, 1.00m), Position(kernel, Nut, Plant));

        var result = Run(kernel, Activate(B, Std2027, Dec(1)));

        var activated = Assert.Single(Emitted<StandardCostActivated>(result));
        Assert.Equal(
            new[] { new StandardRevaluationLine(Plant, 55m, 220.00m, 11.00m), new StandardRevaluationLine(Shop, 3m, 12.00m, 0.60m) },
            activated.Revaluations.OrderBy(r => r.LocationCode, StringComparer.Ordinal));
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 11.60m, [Revaluation] = -11.60m }, ByAccount(kernel, "SV-1"));
        Assert.Equal((55m, 231.00m), Position(kernel, B, Plant));
        Assert.Equal((3m, 12.60m), Position(kernel, B, Shop));

        var nut = Run(kernel, Activate(Nut, Std2027, Dec(1)));
        var nutActivated = Assert.Single(Emitted<StandardCostActivated>(nut));
        Assert.Null(nutActivated.DocumentNo);
        Assert.Empty(nutActivated.Revaluations);
        Assert.Empty(nut.Numbers);
        Assert.Empty(nut.JournalEntries);
        Assert.Equal(Std2027, Standard(kernel, Nut)!.ActiveVersion);
        Assert.Equal((3m, 1.00m), Position(kernel, Nut, Plant));
    }

    // --- MF37 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF37_activating_T_revalues_finished_goods_on_1530()
    {
        var kernel = Mf36Kernel();
        Run(kernel, Activate(B, Std2027, Dec(1)));
        Assert.Equal(68.31m, Table2027.Total);
        Assert.Equal((10m, 674.70m), Position(kernel, T, Plant));

        var result = RunSimulated(kernel, Activate(T, Std2027, Dec(1)));

        Assert.Equal("SV-2", No(result, SvSeries));
        Assert.Equal(8.40m, Round2(10m * 68.31m) - 674.70m);
        Assert.Equal(new Dictionary<string, decimal> { [FinishedGoods] = 8.40m, [Revaluation] = -8.40m }, ByAccount(kernel, "SV-2"));
        Assert.Equal(683.10m, StockBalance(kernel, FinishedGoods, T, Plant));
        Assert.Equal((10m, 683.10m), Position(kernel, T, Plant));
    }

    // --- MF38 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF38_activating_the_earlier_version_again_is_the_compensating_command_and_restores_the_value_to_the_cent()
    {
        var kernel = Mf36Kernel();
        Run(kernel, Activate(B, Std2027, Dec(1)));
        Run(kernel, Activate(T, Std2027, Dec(1)));

        var result = RunSimulated(kernel, Activate(B, Std2026, Dec(2)));

        Assert.Equal("SV-3", No(result, SvSeries));
        var activated = Assert.Single(Emitted<StandardCostActivated>(result));
        Assert.Equal((Std2026, (string?)Std2027), (activated.VersionCode, activated.PreviousVersion));
        Assert.Equal(new[] { new StandardRevaluationLine(Plant, 58m, 243.60m, -11.60m) }, activated.Revaluations);
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = -11.60m, [Revaluation] = 11.60m }, ByAccount(kernel, "SV-3"));
        Assert.Equal((58m, 232.00m), Position(kernel, B, Plant));
        Assert.Equal(232.00m, StockBalance(kernel, InventoryAccount, B, Plant));
        Assert.Equal(0m, Balance(kernel, Revaluation) + 8.40m); // only T's SV-2 is left on 4060
        Assert.Equal((Std2026, (DateOnly?)Dec(2)), (Standard(kernel, B)!.ActiveVersion, Standard(kernel, B)!.ActiveFrom));
    }

    // --- MF39 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF39_activation_is_refused_before_the_effective_date_for_an_item_that_is_not_standard_twice_and_without_an_entry()
    {
        var kernel = Mf36Kernel();
        Run(kernel, Set(Std2027, W, 5.00m)); // a planned cost of an average item

        Error(Refuse(kernel, Activate(B, Std2027, Nov(30))), "standard-cost.before-effective", "postingDate");
        Error(Refuse(kernel, Activate(W, Std2027, Dec(1))), "standard-cost.not-standard-item", "itemNo");
        var missing = Error(Refuse(kernel, Activate(Nut, Std2027, Dec(1))), "standard-cost.entry-missing", "itemNo");
        Assert.Equal("standard-cost.set", missing.Suggestion?.Command);

        Run(kernel, Activate(B, Std2027, Dec(1)));
        Error(Refuse(kernel, Activate(B, Std2027, Dec(3))), "standard-cost.already-active");
        Assert.Equal(Std2027, Standard(kernel, B)!.ActiveVersion);
    }

    [Fact]
    public void MF39_activation_is_refused_before_the_latest_movement_of_any_stream_of_the_item()
    {
        var kernel = Mf36Kernel();
        Run(kernel, StockOut(Dec(2), Plant, ILine(B, 1m)));

        var error = Error(Refuse(kernel, Activate(B, Std2027, Dec(1))), "stock.backdated", "postingDate");
        Assert.Equal((B, Plant, "2026-12-02"), (Arg(error, "item"), Arg(error, "location"), Arg(error, "lastDate")));
        Assert.Equal(Std2026, Standard(kernel, B)!.ActiveVersion);

        Run(kernel, Activate(B, Std2027, Dec(2)));
        Assert.Equal((57m, Round2(57m * 4.20m)), Position(kernel, B, Plant));
    }

    [Fact]
    public void MF39_activation_is_refused_in_a_closed_period()
    {
        var kernel = NewKernel(CostVersion("STD-OCT", Oct(1)), Set("STD-OCT", B, 4.10m));

        Error(Refuse(kernel, Activate(B, "STD-OCT", Oct(15))), "period.closed", "postingDate");
    }

    // --- MF40 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF40_simulating_activate_all_previews_every_revaluation_and_number_writes_nothing_and_equals_the_execution()
    {
        var kernel = NewKernel(
        [
            .. GStock(), .. GMo1StandIn(),
            .. Version2027(Set(Std2027, B, 4.20m), Set(Std2027, T, Table2027), Set(Std2027, Ms, new CostElements(Material: 400.00m, Labour: 420.00m))),
            RollUp(Std2027, Tp),
        ]);
        Assert.Equal(80.31m, Entry(kernel, Tp, Std2027).Elements.Total);
        var before = Footprint(kernel);
        Command[] activateAll = [Activate(B, Std2027, Dec(1)), Activate(T, Std2027, Dec(1)), Activate(Tp, Std2027, Dec(1)), Activate(Ms, Std2027, Dec(1))];
        var plan = new CommandPlan(Id(), activateAll);

        var simulated = kernel.Simulate(TestContexts.Default, plan);

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(before, Footprint(kernel));
        Assert.Equal(Std2026, Standard(kernel, B)!.ActiveVersion);
        Assert.Equal(new[] { "SV-1", "SV-2" }, simulated.Numbers.Where(n => n.Series == SvSeries).Select(n => n.Value));
        var previews = Emitted<StandardCostActivated>(simulated);
        Assert.Equal(new[] { B, T, Tp, Ms }, previews.Select(a => a.ItemNo));
        Assert.Equal(new[] { (string?)"SV-1", "SV-2", null, null }, previews.Select(a => a.DocumentNo));
        Assert.Equal(new[] { 11.60m, 8.40m }, previews.SelectMany(a => a.Revaluations).Select(r => r.Value));

        var executed = kernel.Execute(TestContexts.Default, plan);

        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal(Describe(simulated), Describe(executed));
        Assert.Equal(new[] { Std2027, Std2027, Std2027, Std2027 }, new[] { B, T, Tp, Ms }.Select(i => Standard(kernel, i)!.ActiveVersion));
    }

    // --- property: revaluation sums and the compensating activation -------------------------------------------------------

    private static readonly decimal[] NewStandards = [4.20m, 3.99m, 0.333333m, 4.000001m, 7.777777m, 4.00m, 12.50m];

    /// <summary>
    /// For any quantities of B at PLANT and SHOP and any new standard: activation revalues each stream by exactly
    /// round(Q × new) − V (zero left out), the entry nets to zero with 1500 per stream equal to the stream's change and 4060
    /// the opposite of their sum, every stream ends at round(Q × new), and activating STD-2026 again restores every value
    /// and the inventory account per stream to the cent. Replay rebuilds the same state.
    /// </summary>
    [Fact]
    public void Property_activation_revalues_every_stream_to_the_rule_and_the_earlier_version_restores_it()
    {
        Gen.Select(Gen.Int[1, 100], Gen.Int[0, 40], Gen.Int[0, NewStandards.Length - 1]).Sample(
            sample =>
            {
                var (received, moved, standard) = sample;
                var transfer = Math.Min(moved, received);
                var s = NewStandards[standard];
                Command[] history =
                [
                    StockIn(Nov(2), Plant, RLine(B, received, null)),
                    .. transfer > 0 ? new Command[] { new PostStockTransfer(Id(), Nov(3), Plant, Shop, [new StockTransferLine(B, transfer)]) } : [],
                    CostVersion(Std2027, Dec(1)),
                    Set(Std2027, B, s),
                ];
                var kernel = NewKernel(history);
                var before = new[] { Plant, Shop }.ToDictionary(l => l, l => Position(kernel, B, l));
                foreach (var (location, (q, v)) in before)
                {
                    Assert.Equal(Round2(q * 4.00m), v);
                }

                var result = Run(kernel, Activate(B, Std2027, Dec(1)));

                var activated = Assert.Single(Emitted<StandardCostActivated>(result));
                var expected = before
                    .Where(p => Round2(p.Value.Quantity * s) - p.Value.Value != 0m)
                    .Select(p => new StandardRevaluationLine(p.Key, p.Value.Quantity, p.Value.Value, Round2(p.Value.Quantity * s) - p.Value.Value))
                    .OrderBy(r => r.LocationCode, StringComparer.Ordinal)
                    .ToArray();
                Assert.Equal(expected, activated.Revaluations.OrderBy(r => r.LocationCode, StringComparer.Ordinal));
                Assert.Equal(expected.Length == 0 ? null : "SV-1", activated.DocumentNo);
                var total = expected.Sum(r => r.Value);
                Assert.Equal(-total, Balance(kernel, Revaluation));
                foreach (var (location, (q, _)) in before)
                {
                    Assert.Equal(Round2(q * s), Position(kernel, B, location).Value);
                    Assert.Equal(Round2(q * s), StockBalance(kernel, InventoryAccount, B, location));
                }

                Run(kernel, Activate(B, Std2026, Dec(1)));

                foreach (var (location, position) in before)
                {
                    Assert.Equal(position, Position(kernel, B, location));
                    Assert.Equal(position.Value, StockBalance(kernel, InventoryAccount, B, location));
                }

                Assert.Equal(0m, Balance(kernel, Revaluation));
                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 25,
            threads: 1,
            print: sample => sample.ToString());
    }
}
