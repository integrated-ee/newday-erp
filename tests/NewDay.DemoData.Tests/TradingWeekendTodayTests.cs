namespace NewDay.DemoData.Tests;

/// <summary>
/// Errata DTE26 and DTE40 when Today is not a working day (docs/specs/demo-data.md 4.12; orchestrator ruling of 7 Dec
/// 2026): "Today" in both means the last working day on or before Today. With <c>--today</c> Sat 5 Dec 2026 no stock
/// stage runs on Today, so the held-back receipt invoice and the partial sales line must both be made on Fri 4 Dec.
/// </summary>
public sealed class TradingWeekendTodayTests
{
    private static readonly DateOnly Saturday = new(2026, 12, 5);
    private static readonly DateOnly Friday = new(2026, 12, 4);

    [Fact]
    public async Task On_a_Saturday_Today_the_held_back_receipt_and_the_partial_line_are_made_on_Friday_and_verify_passes()
    {
        Assert.Equal(DayOfWeek.Saturday, Saturday.DayOfWeek);
        Assert.Equal(Friday, Trading.PreviousWorkingDay(Saturday));

        var run = (await Demo.RunAsync(Trading.SmallRun(today: Saturday))).AssertComplete();
        var verify = await DemoGenerator.VerifyAsync(run.Options, run.Target, Demo.Settings(), Demo.Ct);

        // verify passes, the smoke list's back order (DTE37) included.
        var smoke = Assert.Single(verify.Checks, c => c.Id == "smoke");
        Assert.True(smoke.Passed, "smoke: " + string.Join("; ", smoke.Findings));
        Assert.True(verify.Passed, string.Join("; ", verify.Checks.Where(c => !c.Passed).SelectMany(c => c.Findings.Select(f => $"{c.Id}: {f}"))));

        // No stock stage on the Saturday: nothing in the stock ledger is dated after Friday.
        Assert.DoesNotContain(run.Events("stock.movement-posted"), m => m.Date("postingDate") > Friday);

        // DTE26: at least one receipt is received and not invoiced at Today.
        var invoicedReceipts = run.Events("purchase.receipt-invoiced").Select(e => e.Str("receiptNo")).ToHashSet(StringComparer.Ordinal);
        var open = run.Events("purchase.receipt-posted").Where(r => !invoicedReceipts.Contains(r.Str("no"))).ToArray();
        Assert.NotEmpty(open);
        Assert.True(TradingLedger.Balance(run.Kernel.Journal, "2110") < 0m, "GRNI (2110) is not a credit at Today, so no receipt is open.");

        // DTE40: a sales line shipped in part on Fri 4 Dec still has a quantity to ship, and nothing shipped after it.
        var ordered = run.Events("sales.order-created")
            .SelectMany(o => o.Arr("lines").Select(l => (Key: (o.Str("no"), l.Get("lineNo").GetInt32()), Quantity: l.Dec("quantity"))))
            .ToDictionary(x => x.Key, x => x.Quantity);
        var shipped = run.Events("sales.shipment-posted")
            .SelectMany(s => s.Arr("lines").Select(l => (Key: (s.Str("orderNo"), l.Get("orderLineNo").GetInt32()), Date: s.Date("postingDate"), Quantity: l.Dec("quantity"))))
            .GroupBy(x => x.Key)
            .ToDictionary(g => g.Key, g => (Total: g.Sum(x => x.Quantity), Last: g.Max(x => x.Date)));
        Assert.DoesNotContain(shipped.Values, s => s.Last > Friday);
        var partial = shipped.Where(kv => kv.Value.Last == Friday && kv.Value.Total > 0m && kv.Value.Total < ordered[kv.Key]).ToArray();
        Assert.True(partial.Length > 0, "No sales line shipped in part on Fri 4 Dec with a quantity still to ship.");
    }
}
