using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD80–DD84, DD96 (memory) and DD98 on the small trading run on <c>memory</c> (docs/specs/demo-data.md 7, 9.9): the checks
/// V11–V15 of <c>verify</c>, and wherever the kernel lets a test see it, the invariant itself from the kernel's own log,
/// journal and audit trail (inventory equals stock, GRNI and SNI, costing twice changes nothing, stock never negative).
/// </summary>
[Collection(TradingRunGroup.Name)]
public sealed class TradingInvariantTests(TradingRunFixture fixture)
{
    private const string Inventory = "1500";
    private const string Grni = "2110";
    private const string Sni = "1510";

    private RecordedRun Run => fixture.Run.AssertComplete();

    private void Passed(string id)
    {
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == id);
        Assert.True(check.Passed, $"{id}: {string.Join("; ", check.Findings)}");
    }

    [Fact]
    public void Verify_after_generate_has_V11_to_V15_and_no_D3_check_and_every_check_passes()
    {
        // 7 and DD96: V11–V15 are D2's; V16–V19 are D3 only.
        var ids = fixture.Verify.Checks.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in new[] { "V1", "V2", "V3", "V4", "V5", "V6", "V7", "V9", "V10", "V11", "V12", "V13", "V14", "V15", "smoke", "key-figures" })
        {
            Assert.Contains(id, ids);
        }

        Assert.DoesNotContain(ids, id => id is "V16" or "V17" or "V18" or "V19");
        Assert.True(fixture.Verify.Passed, string.Join("; ", fixture.Verify.Checks.Where(c => !c.Passed).SelectMany(c => c.Findings.Select(f => $"{c.Id}: {f}"))));
        Assert.Equal(Demo.Canonical(fixture.Verify), Demo.Canonical(Run.Report.Verification));
    }

    [Fact]
    public void DD80_V11_the_inventory_account_has_no_unreferenced_balance_and_nothing_is_left_uncosted()
    {
        // [SCENARIO] DD80.
        Passed("V11");
        var journal = Run.Kernel.Journal;
        var lines = TradingLedger.Lines(journal, Inventory).ToArray();
        Assert.NotEmpty(lines);
        Assert.Equal(0m, lines.Where(x => x.Line.Stock is null).Sum(x => x.Line.Amount.Amount));
        Assert.True(TradingLedger.Balance(journal, Inventory) > 0m, "The inventory account is not positive at Today.");

        // Per item and location the balance is never negative, and it is 0 wherever the stock ledger holds nothing.
        var replay = StockReplay.Of(Run.Kernel.Log);
        foreach (var group in lines.Where(x => x.Line.Stock is not null).GroupBy(x => x.Line.Stock!))
        {
            var value = group.Sum(x => x.Line.Amount.Amount);
            Assert.True(value >= 0m, $"{group.Key} has a negative inventory balance {value}.");
            if (replay.At(group.Key.Item, group.Key.Location) == 0m)
            {
                Assert.True(value == 0m, $"{group.Key} has no stock but a value of {value}.");
            }
        }

        // No cost pending: for every item and location with movements, costing reached the newest movement's version.
        var newest = Run.Events("stock.movement-posted")
            .GroupBy(m => (m.Str("itemNo"), m.Str("locationCode")))
            .ToDictionary(g => g.Key, g => g.Max(m => m.Get("version").GetInt64()));
        var costed = Run.Events("cost.applied")
            .GroupBy(c => (c.Str("itemNo"), c.Str("locationCode")))
            .ToDictionary(g => g.Key, g => g.Max(c => c.Get("toVersion").GetInt64()));
        Assert.All(newest, n => Assert.True(
            costed.TryGetValue(n.Key, out var to) && to >= n.Value,
            $"{n.Key} has movements up to version {n.Value} but is costed to {(costed.TryGetValue(n.Key, out var t) ? t : 0)}."));
    }

    [Fact]
    public void DD81_V12_GRNI_is_a_credit_at_Today_and_USD_receipts_are_valued_at_the_receipt_day_s_rate()
    {
        // [SCENARIO] DD81.
        Passed("V12");
        Assert.True(TradingLedger.Balance(Run.Kernel.Journal, Grni) < 0m, "2110 is not a credit at Today, though receipts of the last days are not invoiced (4.10).");
        var invoiced = Run.Events("purchase.receipt-invoiced").Select(e => e.Str("receiptNo")).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(Run.Events("purchase.receipt-posted"), r => !invoiced.Contains(r.Str("no")));

        // The rates the owner set (3.1: every Monday and month end), latest valid on or before the receipt day.
        var rates = Run.CommandsNamed("currency.set-exchange-rate").Where(c => c.Str("currency") == "USD")
            .Select(c => (From: c.Date("validFrom"), Rate: c.Dec("rate"))).OrderBy(r => r.From).ToArray();
        Assert.NotEmpty(rates);
        var usd = Run.Events("purchase.receipt-posted").SelectMany(r => r.Arr("lines").Select(l => (Receipt: r, Line: l)))
            .Where(x => x.Line.Str("currency") == "USD").ToArray();
        Assert.NotEmpty(usd);
        foreach (var (receipt, line) in usd)
        {
            var date = receipt.Date("postingDate");
            var rate = rates.Last(r => r.From <= date).Rate;
            Assert.Equal(rate, line.Dec("rate"));
            Assert.Equal(Math.Round(line.Dec("sourceValue") * rate, 2, MidpointRounding.AwayFromZero), line.Dec("value"));
        }
    }

    [Fact]
    public void DD82_V13_shipped_not_invoiced_holds_exactly_the_shipments_of_Today()
    {
        // [SCENARIO] DD82: T6 invoices every shipment of the previous working day, so at Today only Today's are open.
        Passed("V13");
        var invoiced = Run.Events("sales.shipment-invoiced").Select(e => e.Str("shipmentNo")).ToHashSet(StringComparer.Ordinal);
        var shipments = Run.Events("sales.shipment-posted").ToArray();
        var open = shipments.Where(s => !invoiced.Contains(s.Str("no"))).Select(s => s.Str("no")).Order(StringComparer.Ordinal).ToArray();
        var ofToday = shipments.Where(s => s.Date("postingDate") == Trading.Today).Select(s => s.Str("no")).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(ofToday);
        Assert.Equal(ofToday, open);
        Assert.True(TradingLedger.Balance(Run.Kernel.Journal, Sni) > 0m, "1510 is not positive at Today.");
    }

    [Fact]
    public void DD83_V14_simulated_cost_adjust_is_up_to_date_everywhere() => Passed("V14");

    [Fact]
    public void DD84_V15_no_running_quantity_drops_below_zero_and_every_serial_is_on_hand_at_most_once()
    {
        // [SCENARIO] DD84 (the model's equality with stock.on-hand is V15 itself; TradingVerifyTests proves V15 catches a difference).
        Passed("V15");
        var replay = StockReplay.Of(Run.Kernel.Log);
        Assert.Empty(replay.Problems);
        Assert.NotEmpty(replay.OnHand);
        Assert.Contains(replay.Serials, s => s.Value == 1);
        Assert.All(replay.Serials, s => Assert.InRange(s.Value, 0, 1));
    }

    [Fact]
    public void DD96_V5_on_memory_is_asserted_and_replay_rebuilds_identical_state()
    {
        // [SCENARIO] DD96, memory half: Replay() replays in commit order, so V5 is an assertion here (decision 35).
        Passed("V5");
        ReplayAssert.RebuildsIdenticalState(Run.Kernel);
        LedgerAssert.Balanced(Run.Kernel);
    }

    [Fact]
    public void DD98_average_items_get_no_cost_adjustment_and_FIFO_items_are_adjusted_in_the_month_of_their_price_difference()
    {
        // [SCENARIO] DD98.
        var costing = Run.Kernel.Journal.Where(TradingLedger.IsCostingEntry).ToArray();
        Assert.NotEmpty(costing);
        var costingCommands = Trading.CostingAudit(Run).Select(a => a.CommandId).ToHashSet();
        Assert.All(costing, e => Assert.Contains(e.CommandId, costingCommands));

        // Average items: none in the small run (4.9: no adjustment beyond rounding, and none at all here).
        var averageLines = costing.SelectMany(e => e.Entry.Lines).Where(l => l.Stock is { } s && Trading.GroupOf(s.Item).Method == "average").ToArray();
        Assert.Empty(averageLines);

        // FIFO items with a price difference have CA lines in that month.
        var fifoPriceDifferences = Run.Events("stock.movement-posted")
            .Where(m => Trading.Kind(m) == "price-difference" && Trading.GroupOf(m.Str("itemNo")).Method == "fifo")
            .Select(m => (Item: m.Str("itemNo"), Month: Demo.MonthStart(m.Date("postingDate"))))
            .Distinct()
            .ToArray();
        Assert.NotEmpty(fifoPriceDifferences);
        foreach (var (item, month) in fifoPriceDifferences)
        {
            Assert.True(
                costing.Any(e => Demo.MonthStart(e.Entry.PostingDate) == month && e.Entry.Lines.Any(l => l.Stock?.Item == item)),
                $"FIFO item {item} has a price difference in {month:yyyy-MM} but no CA line that month.");
        }

        // Erratum DTE41: a FIFO line gets a price difference only when a CA line for the item in that month is certain,
        // whether or not any of the difference stayed on hand. So every invoiced FIFO difference has a CA line that month.
        var invoiceMonth = Run.Events("purchase.invoice-posted").ToDictionary(i => i.Str("no"), i => Demo.MonthStart(i.Date("postingDate")), StringComparer.Ordinal);
        var invoicedDifferences = Run.Events("purchase.receipt-invoiced")
            .SelectMany(e => e.Arr("lines").Where(l => l.Dec("difference") != 0m && Trading.GroupOf(l.Str("itemNo")).Method == "fifo")
                .Select(l => (Item: l.Str("itemNo"), Month: invoiceMonth[e.Str("invoiceNo")])))
            .Distinct()
            .ToArray();
        Assert.NotEmpty(invoicedDifferences);
        Assert.All(invoicedDifferences, d => Assert.True(
            costing.Any(e => Demo.MonthStart(e.Entry.PostingDate) == d.Month && e.Entry.Lines.Any(l => l.Stock?.Item == d.Item)),
            $"FIFO item {d.Item} was invoiced with a price difference in {d.Month:yyyy-MM} but has no CA line that month."));

        // A shipment's cost equals what it took from the layers.
        var shipments = Run.Events("stock.movement-posted").Where(m => Trading.Kind(m) == "shipment")
            .Select(m => (m.Str("itemNo"), m.Str("locationCode"), m.Get("version").GetInt64())).ToHashSet();
        var taken = Run.Events("cost.applied")
            .Where(c => Trading.GroupOf(c.Str("itemNo")).Method == "fifo")
            .SelectMany(c => c.Arr("lines").Select(l => (Key: (c.Str("itemNo"), c.Str("locationCode"), l.Get("version").GetInt64()), Line: l)))
            .Where(x => shipments.Contains(x.Key) && x.Line.Arr("takes").Count > 0)
            .ToArray();
        Assert.NotEmpty(taken);
        Assert.All(taken, x => Assert.Equal(Math.Abs(x.Line.Arr("takes").Sum(t => t.Dec("value"))), Math.Abs(x.Line.Dec("actual"))));
    }
}
