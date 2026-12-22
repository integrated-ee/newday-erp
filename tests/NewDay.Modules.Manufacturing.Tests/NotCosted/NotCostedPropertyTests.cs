using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Manufacturing.Tests.CloseFootprint;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.NotCosted;

/// <summary>#814 on random histories: which notice runs are refused, that nothing throws, and that the worker still catches up.</summary>
public sealed class NotCostedPropertyTests(ITestOutputHelper output)
{
    private const string Refused = "refused: names a posting not costed yet";
    private const string Accepted = "accepted";
    private const string LaterInTheRun = "refused for a later notice of the run";
    private const string OfAReversal = "refused for a reversal";

    [Fact]
    public void Property_a_notice_run_by_hand_is_refused_exactly_when_it_names_a_posting_not_costed_yet()
    {
        // [PROPERTY] #814: 100 of #809's random histories (standard, actual-cost and subcontracted orders, late invoices,
        // reversals, period closes, both workers stopping and starting). After every step each order with waiting notices is
        // asked by hand for the next one, or for a run of two or three. The oracle reads the movement rows and the notices
        // alone. A run that names an uncosted posting is refused with #814's error, simulate as commit, and nothing is written;
        // every other run is accepted; none throws. At the end the workers run: the worker never got the refusal, every order
        // has costed its postings and applied its notices, every entry balances, and the replay rebuilds identical state.
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal) { [Refused] = 0, [Accepted] = 0, [LaterInTheRun] = 0, [OfAReversal] = 0 };

        CloseHistory.Steps.Sample(
            steps =>
            {
                var history = CloseHistory.Begin();
                foreach (var step in steps)
                {
                    history.Apply(step);
                    foreach (var order in new Scan(history.H.Kernel.Streams()).Orders.Where(o => o.Notices.Count > 0))
                    {
                        AskByHand(history.H, order, 1 + (step.B % 3), seen);
                    }
                }

                history.H.Start();
                Assert.DoesNotContain(history.H.ProductionAttempts, a => a.Error?.Code == Code);
                Assert.All(new Scan(history.H.Kernel.Streams()).Orders, o => Assert.Null(o.PendingDate));
                EveryEntryBalances(history.H.Kernel);
                ReplayAssert.RebuildsIdenticalState(history.H.Kernel);
            },
            iter: 100,
            threads: 1,
            print: steps => string.Join("\n", steps.Select(s => s.ToString())));

        foreach (var (what, times) in seen)
        {
            output.WriteLine($"{what}: {times}");
        }

        // Not vacuous. The other two are rarer, so they are only printed; NotCostedTests always has them.
        Assert.True(seen[Refused] > 0, "No history asked for a notice of an uncosted posting.");
        Assert.True(seen[Accepted] > 0, "No history asked for a notice that could be applied.");
    }

    private static void AskByHand(ManufacturingHarness h, OrderFacts order, int count, SortedDictionary<string, int> seen)
    {
        var run = order.Notices.OrderBy(n => n.N).Take(count).ToArray();
        var command = Notices(order.Order.No, run[0].N, run[^1].N);

        // A batch ends with its first date, so a notice of another date does not count.
        var waiting = run.TakeWhile(n => n.Date == run[0].Date).FirstOrDefault(n => NotCostedOf(order, n).Length > 0);
        if (waiting is null)
        {
            var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(simulated.Succeeded, $"{Json(command)} names only costed postings, but got {Json(simulated.Errors)}");
            seen[Accepted]++;
            return;
        }

        var postings = NotCostedOf(order, waiting);
        AssertRefused(h, command, [.. postings.Select(p => p.DocumentNo!)], waiting.N);
        seen[Refused]++;
        seen[LaterInTheRun] += waiting.N > run[0].N ? 1 : 0;
        seen[OfAReversal] += postings.Any(p => p.Kind == ProductionMovementKind.Reversal) ? 1 : 0;
    }
}
