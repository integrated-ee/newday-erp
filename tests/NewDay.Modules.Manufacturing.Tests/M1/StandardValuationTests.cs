using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Inventory.Tests.B;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md §5 "Standard valuation and purchase price variance (M1)", the stock-document part: MF44–MF47
/// and the table "A standard item's value rule": after every line the stream's value is exactly round(Q_after × s); a stated
/// value's difference goes to PPV, a transfer-in's to the inventory adjustment account, a reversal's rule difference to
/// the adjustment account. MF47 is a property over random M1 histories, with the costing worker running.
/// </summary>
public sealed class StandardValuationTests
{
    private static Dictionary<string, decimal> ByAccount(InMemoryKernel kernel, string documentNo) =>
        Entries(kernel, documentNo)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => l.Account)
            .Where(g => g.Sum(l => l.Amount.Amount) != 0m)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount));

    private static StockMovementLine LastLine(InMemoryKernel kernel, string item, string location) =>
        Assert.Single(Movement(kernel, item, location, StockVersion(kernel, item, location))!.Lines);

    // --- MF44 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF44_a_stock_receipt_with_a_unit_cost_puts_the_difference_on_PPV_and_one_without_is_valued_at_the_rule()
    {
        var kernel = NewKernel(GStock());
        Assert.Equal((100m, 400.00m), Position(kernel, B, Plant));

        var stated = RunSimulated(kernel, StockIn(Nov(6), Plant, RLine(B, 3m, 4.10m, offset: Adjustment)));

        var first = No(stated, "ST");
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 12.00m, [Adjustment] = -12.30m, [Ppv] = 0.30m }, ByAccount(kernel, first));
        Assert.Equal(12.00m, Entries(kernel, first).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Stock == new StockRef(B, Plant)).Sum(l => l.Amount.Amount));
        Assert.Equal((103m, 412.00m), Position(kernel, B, Plant));
        Assert.Equal(12.00m, LastLine(kernel, B, Plant).Value);

        var atRule = RunSimulated(kernel, StockIn(Nov(6), Plant, RLine(B, 2m, null, offset: Adjustment)));

        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 8.00m, [Adjustment] = -8.00m }, ByAccount(kernel, No(atRule, "ST")));
        Assert.Equal((105m, 420.00m), Position(kernel, B, Plant));
        Assert.Equal(0.30m, Balance(kernel, Ppv));
    }

    // --- MF45 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF45_a_standard_with_six_decimals_keeps_the_stream_at_round_Q_times_s_and_the_cent_differences_go_to_PPV()
    {
        const decimal s = 0.333333m;
        var kernel = NewKernel();

        var values = new List<decimal>();
        var documents = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var result = Run(kernel, StockIn(Nov(6), Plant, RLine(Nut, 1m, s, offset: Adjustment)));
            documents.Add(No(result, "ST"));
            values.Add(LastLine(kernel, Nut, Plant).Value);
        }

        Assert.Equal(new[] { Round2(1 * s), Round2(2 * s) - Round2(1 * s), Round2(3 * s) - Round2(2 * s) }, values);
        Assert.Equal(new[] { 0.33m, 0.34m, 0.33m }, values);
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 0.33m, [Adjustment] = -0.33m }, ByAccount(kernel, documents[0]));
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 0.34m, [Adjustment] = -0.33m, [Ppv] = -0.01m }, ByAccount(kernel, documents[1]));
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 0.33m, [Adjustment] = -0.33m }, ByAccount(kernel, documents[2]));
        Assert.Equal((3m, 1.00m), Position(kernel, Nut, Plant));

        Run(kernel, StockOut(Nov(7), Plant, ILine(Nut, 1m)));

        Assert.Equal(0.33m, Math.Abs(LastLine(kernel, Nut, Plant).Value));
        Assert.Equal((2m, Round2(2 * s)), Position(kernel, Nut, Plant));
        Assert.Equal(0.67m, StockBalance(kernel, InventoryAccount, Nut, Plant));

        var count = new PostStockCount(Id(), Nov(8), Plant, Nov(8), [Members.Jaan], "Year-end count",
            [new StockCountLine(Nut, 3m, UnitCost: 0.40m)]);
        Error(Refuse(kernel, count), "count.unit-cost-standard", "lines[0].unitCost");

        // Without the unit cost the surplus is valued at the rule.
        Run(kernel, count with { CommandId = Id(), Lines = [new StockCountLine(Nut, 3m)] });
        Assert.Equal((3m, 1.00m), Position(kernel, Nut, Plant));
    }

    // --- MF46 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF46_a_transfer_is_valued_at_the_rule_on_both_sides_and_its_reversal_after_a_new_standard_too()
    {
        var kernel = NewKernel(GStock());
        var adjustment = Balance(kernel, Adjustment);

        var transfer = Run(kernel, new PostStockTransfer(Id(), Nov(10), Plant, Shop, [new StockTransferLine(B, 3m)]));
        var transferNo = No(transfer, "ST");

        Assert.Equal(12.00m, 400.00m - Round2(97m * 4.00m));
        Assert.Equal(12.00m, Math.Abs(LastLine(kernel, B, Plant).Value));
        Assert.Equal(12.00m, Math.Abs(LastLine(kernel, B, Shop).Value));
        Assert.Equal((97m, 388.00m), Position(kernel, B, Plant));
        Assert.Equal((3m, 12.00m), Position(kernel, B, Shop));
        Assert.Equal(adjustment, Balance(kernel, Adjustment));

        Run(kernel, CostVersion(Std2027, Dec(1)));
        Run(kernel, Set(Std2027, B, 4.20m));
        Run(kernel, Activate(B, Std2027, Dec(1)));
        Assert.Equal((97m, 407.40m), Position(kernel, B, Plant));
        Assert.Equal((3m, 12.60m), Position(kernel, B, Shop));

        Run(kernel, new ReverseStockDocument(Id(), transferNo, Dec(2)));

        Assert.Equal(12.60m, Math.Abs(LastLine(kernel, B, Shop).Value));
        Assert.Equal(Round2(100m * 4.20m) - Round2(97m * 4.20m), Math.Abs(LastLine(kernel, B, Plant).Value));
        Assert.Equal(12.60m, Math.Abs(LastLine(kernel, B, Plant).Value));
        Assert.Equal((100m, 420.00m), Position(kernel, B, Plant));
        Assert.Equal((0m, 0m), Position(kernel, B, Shop));
        Assert.Equal(adjustment, Balance(kernel, Adjustment));
        Assert.Equal(420.00m, StockBalance(kernel, InventoryAccount, B, Plant));
        Assert.Equal(0m, StockBalance(kernel, InventoryAccount, B, Shop));
    }

    [Fact]
    public void MF46_a_transfer_in_whose_rule_value_differs_from_the_transfer_out_puts_the_cent_on_the_adjustment_account()
    {
        // NUT: PLANT 3 / 1.00, SHOP 1 / 0.33. Moving 1: out 1.00 − round(2 × s) = 0.33; in round(2 × s) − 0.33 = 0.34; Δ 0.01.
        const decimal s = 0.333333m;
        var kernel = NewKernel(
            StockIn(Nov(6), Plant, RLine(Nut, 3m, null)),
            StockIn(Nov(6), Shop, RLine(Nut, 1m, null)));
        Assert.Equal((3m, 1.00m), Position(kernel, Nut, Plant));
        Assert.Equal((1m, 0.33m), Position(kernel, Nut, Shop));
        var adjustment = Balance(kernel, Adjustment);

        var transfer = Run(kernel, new PostStockTransfer(Id(), Nov(7), Plant, Shop, [new StockTransferLine(Nut, 1m)]));

        Assert.Equal(1.00m - Round2(2m * s), Math.Abs(LastLine(kernel, Nut, Plant).Value));
        Assert.Equal(Round2(2m * s) - 0.33m, Math.Abs(LastLine(kernel, Nut, Shop).Value));
        Assert.Equal((2m, 0.67m), Position(kernel, Nut, Plant));
        Assert.Equal((2m, 0.67m), Position(kernel, Nut, Shop));
        Assert.Equal(new Dictionary<string, decimal> { [InventoryAccount] = 0.01m, [Adjustment] = -0.01m }, ByAccount(kernel, No(transfer, "ST")));
        Assert.Equal(adjustment - 0.01m, Balance(kernel, Adjustment));
        Assert.Equal(0m, Balance(kernel, Ppv));
    }

    [Fact]
    public void A_group_with_a_standard_item_but_without_the_PPV_or_revaluation_account_refuses_its_postings()
    {
        // The rule "inventory.standard-accounts-missing" (Changes to other specs, Inventory) on a group made without them.
        const string parts = "PARTS";
        var kernel = NewKernel(
            new NewDay.Modules.Finance.CreateProductPostingGroup(Id(), parts, "Parts"),
            new NewDay.Modules.Finance.CreateAccount(Id(), "1540", "Varud (osad)", NewDay.Modules.Finance.AccountCategory.Asset, DirectPosting: false),
            new SetInventoryPostingSetup(Id(), parts, "1540", Adjustment, Ppv),
            Item("BOLT", "Bolt", "PCS", parts, CostingMethod.Standard),
            CostVersion("C-1", Nov(1)),
            Set("C-1", "BOLT", 1.00m),
            Activate("BOLT", "C-1", Nov(1)));

        Error(Refuse(kernel, StockIn(Nov(2), Plant, RLine("BOLT", 1m, 1.00m))), "inventory.standard-accounts-missing", "lines[0].itemNo");
    }

    // --- MF47 (property) --------------------------------------------------------------------------------------------------

    private static readonly decimal[] Prices = [4.00m, 4.10m, 3.95m, 0.333333m, 0.35m, 4.123456m];

    private static readonly Dictionary<string, decimal> Standards = new(StringComparer.Ordinal) { [B] = 4.00m, [Nut] = 0.333333m };

    /// <summary>
    /// MF47: for any history of stock receipts (with and without a unit cost), issues and transfers of B and NUT, after every
    /// commit every standard stream's value is round(Q × s), the inventory account per stock reference equals it, every
    /// entry balances, and the costing worker (running after each step) posts no adjustment on a standard stream. Replay
    /// rebuilds the state.
    /// </summary>
    [Fact]
    public void MF47_property_every_standard_stream_equals_round_Q_times_s_after_every_commit_and_the_worker_adjusts_nothing()
    {
        var step = Gen.Select(Gen.Int[0, 4], Gen.Int[0, 1], Gen.Int[1, 7], Gen.Int[0, Prices.Length - 1]);
        var coverage = new int[5];

        step.Array[3, 14].Sample(
            steps =>
            {
                var kernel = NewKernel();
                var harness = new CostingHarness(kernel, Company);
                var day = 2;
                foreach (var (kind, which, quantity, price) in steps)
                {
                    var item = which == 0 ? B : Nut;
                    var date = Nov(day++);
                    var plant = Position(kernel, item, Plant).Quantity;
                    var shop = Position(kernel, item, Shop).Quantity;
                    Command? command = kind switch
                    {
                        0 => StockIn(date, Plant, RLine(item, quantity, Prices[price], offset: Adjustment)),
                        1 => StockIn(date, Shop, RLine(item, quantity, null)),
                        2 when plant >= quantity => StockOut(date, Plant, ILine(item, quantity)),
                        3 when plant >= quantity => new PostStockTransfer(Id(), date, Plant, Shop, [new StockTransferLine(item, quantity)]),
                        4 when shop >= quantity => new PostStockTransfer(Id(), date, Shop, Plant, [new StockTransferLine(item, quantity)]),
                        _ => null,
                    };
                    if (command is null)
                    {
                        continue;
                    }

                    coverage[kind]++;
                    var result = harness.Run(command);
                    foreach (var entry in result.JournalEntries)
                    {
                        Assert.Equal(0m, entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
                    }

                    foreach (var (no, standard) in Standards)
                    {
                        foreach (var location in new[] { Plant, Shop })
                        {
                            var (q, v) = Position(kernel, no, location);
                            Assert.Equal(Round2(q * standard), v);
                            Assert.Equal(v, StockBalance(kernel, InventoryAccount, no, location));
                        }
                    }
                }

                Assert.DoesNotContain(
                    kernel.Journal.Where(e => e.Entry.DocumentNo?.StartsWith("CA-", StringComparison.Ordinal) == true).SelectMany(e => e.Entry.Lines),
                    l => l.Stock is { } s && Standards.ContainsKey(s.Item) && l.Amount.Amount != 0m);
                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 30,
            threads: 1,
            print: steps => Json(steps));

        Assert.All(coverage, c => Assert.True(c > 0, $"Every step kind must occur: {string.Join(",", coverage)}"));
    }
}
