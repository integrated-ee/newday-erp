using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;

namespace NewDay.Modules.Manufacturing.Tests.CloseFootprint;

/// <summary>#809 F2 (and F8 in memory): on random histories the production blockers of every month equal the full scan's after every step.</summary>
public sealed class CloseHistoryPropertyTests(ITestOutputHelper output)
{
    private const string LateNotice = "cost-pending: closed order, a notice";
    private const string LateRow = "cost-pending: closed order, a late row";

    [Fact]
    public void F2_property_the_blockers_equal_a_scan_of_every_order_after_every_step_of_a_random_history()
    {
        // [PROPERTY] F2: 100 histories of 20 to 60 steps. After every step the slot's answer for November 2026 to March 2027
        // equals the oracle's; every period.close lists exactly the oracle's blockers, and commits only when there is none.
        // F8: at the end the replay rebuilds identical state.
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            [LateNotice] = 0,
            [LateRow] = 0,
            ["cost-pending: released order"] = 0,
            ["cost-pending: a batch left the rest"] = 0,
            ["variance-unsettled: closed order"] = 0,
            ["variance-unsettled: released order"] = 0,
            ["variance-unsettled again after a settlement"] = 0,
            ["finished orders"] = 0,
            ["period.close refused"] = 0,
            ["period.close committed"] = 0,
        };

        CloseHistory.Steps.Sample(
            steps =>
            {
                var history = CloseHistory.Begin();
                foreach (var step in steps)
                {
                    if (history.Apply(step) is { } close)
                    {
                        Assert.Equal(close.Expected, Texts(close.Result));
                        Assert.False(close.Result.Committed && close.Expected.Length > 0);
                        seen[close.Result.Committed ? "period.close committed" : "period.close refused"]++;
                    }

                    var scan = new Scan(history.H.Kernel.Streams());
                    foreach (var month in Months)
                    {
                        var expected = scan.Blockers(month);
                        var actual = Blockers(history.H.Kernel, month);
                        Assert.True(
                            expected.SequenceEqual(actual, StringComparer.Ordinal),
                            $"After {step}: {scan.Difference(month, expected, actual)}");
                    }

                    Count(scan, seen);
                }

                ReplayAssert.RebuildsIdenticalState(history.H.Kernel);
            },
            iter: 100,
            threads: 1,
            print: steps => string.Join("\n", steps.Select(s => s.ToString())));

        foreach (var (what, times) in seen)
        {
            output.WriteLine($"{what}: {times}");
        }

        // Not vacuous: the histories reach the ways to block, and finished orders beside them. Late costs on a closed order
        // gather in few histories, so a run may miss them; they are only printed, and the F3 and F4 scenarios always have them.
        Assert.All(seen.Where(s => s.Key is not (LateNotice or LateRow)), s => Assert.True(s.Value > 0, $"No history reached: {s.Key}."));
    }

    private static void Count(Scan scan, SortedDictionary<string, int> seen)
    {
        foreach (var o in scan.Orders)
        {
            var closed = o.Order.Status == ProductionOrderStatus.Closed;
            var unsettled = o.UnsettledMonth(Months[^1]) is not null;
            seen[LateNotice] += closed && o.Notices.Count > 0 ? 1 : 0;
            seen[LateRow] += o.Cost?.Closed == true && o.Rows.Any(r => r.Kind == ProductionMovementKind.Subcontract) ? 1 : 0;
            seen["cost-pending: released order"] += !closed && o.Rows.Count > 0 ? 1 : 0;
            seen["cost-pending: a batch left the rest"] += o.Rows.Count > 0 && o.Cost is { Lines.Count: > 0 } ? 1 : 0;
            seen["variance-unsettled: closed order"] += closed && unsettled ? 1 : 0;
            seen["variance-unsettled: released order"] += !closed && unsettled ? 1 : 0;
            seen["variance-unsettled again after a settlement"] += unsettled && o.Settlements.Count > 0 ? 1 : 0;
            seen["finished orders"] += closed && o.PendingDate is null && !unsettled ? 1 : 0;
        }
    }
}
