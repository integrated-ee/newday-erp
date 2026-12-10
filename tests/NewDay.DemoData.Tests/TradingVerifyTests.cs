using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.DemoData.Tests;

/// <summary>
/// V15 is not vacuous (docs/specs/demo-data.md 4.6, 7): one unit issued by hand on Today, after the stock stage and outside
/// the engine's plans, makes <c>stock.on-hand</c> differ from the engine's model, and the run's <c>verify</c> says so.
/// </summary>
public sealed class TradingVerifyTests
{
    [Fact]
    public async Task V15_fails_when_stock_moves_outside_the_engine_s_plans()
    {
        var target = new MemoryTarget();
        string? item = null;
        DemoPlanInterceptor tamper = async (plan, mode, next, ct) =>
        {
            var result = await next(plan, mode, ct);
            if (mode != ExecutionMode.Execute || !result.Committed || item is not null || plan.BusinessDate != Trading.Today || plan.Stage != DemoStage.Bank)
            {
                return result;
            }

            // One unit of an untracked item in a MAIN bin, issued by the owner by hand.
            var replay = StockReplay.Of(target.Kernel.Log);
            var row = replay.OnHand.First(kv => kv.Key.Location == "MAIN" && kv.Key.Bin is not null && kv.Key.Lot is null && kv.Value >= 2m
                && Trading.GroupOf(kv.Key.Item).Tracking == "none").Key;
            item = row.Item;
            var context = plan.Context! with { Actor = DemoActors.Owner, OnBehalfOf = null, Provenance = new Provenance("Found broken on the shelf") };
            using var at = target.Clock.Set(Demo.Tallinn(Trading.Today, 15).AddSeconds(30));
            var issue = new PostStockIssue(Guid.NewGuid(), Trading.Today, "MAIN", [new StockIssueLine(row.Item, 1m, Bin: row.Bin, OffsetAccount: "4000")]);
            var posted = await target.Kernel.ExecuteAsync(context, issue, ct);
            Assert.True(posted.Committed, Demo.Canonical(posted.Errors));
            return result;
        };

        var run = (await Demo.RunAsync(Trading.SmallRun(), target, tamper)).AssertComplete();

        Assert.NotNull(item);
        var verify = Assert.IsType<DemoVerifyReport>(run.Report.Verification);
        var v15 = Assert.Single(verify.Checks, c => c.Id == "V15");
        Assert.False(v15.Passed, "V15 passed although stock.on-hand no longer equals the engine's model.");
        Assert.Contains(v15.Findings, f => f.Contains(item, StringComparison.Ordinal));
        Assert.False(verify.Passed);
    }
}
