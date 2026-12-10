using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The small trading run over <c>api</c> (docs/specs/demo-data.md 2.5, 2.6, 9.9): DD87 (the server's own
/// <c>CostingService</c> costs; the generator sends no costing command and waits for quiescence after setup and every stock
/// stage; plan and ledger fingerprints equal <c>local</c>'s with the <c>CA</c> lines aggregated) and DD93 (a server whose
/// costing service is stopped: <c>demo.costing-timeout</c> at the first wait). Needs Docker.
/// </summary>
[Collection(LocalTradingRunGroup.Name)]
public sealed class TradingApiTests(LocalTradingRunFixture local)
{
    private static DemoOptions ApiRun(string url = "http://localhost/") => Trading.SmallRun() with { Target = DemoTargetKind.Api, Url = new Uri(url) };

    private static bool IsCostPendingRead(ProxiedRequest r) => r.Path.Contains("cost.pending", StringComparison.Ordinal);

    [Fact]
    public async Task DD87_over_api_the_server_costs_the_generator_waits_for_quiescence_and_the_fingerprints_equal_local_s()
    {
        // [SCENARIO] DD87: the test host with its CostingService running; tokens of admin@dev, accountant@dev and the demo agent.
        await using var api = await ApiHost.StartAsync(local.Postgres);
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = (await TargetRun.RunAsync(ApiRun(), target, Demo.Settings(environment: await api.TokensAsync()))).AssertComplete();

        // No costing command from the generator: none in its plans, and no request names one.
        Assert.DoesNotContain(run.Plans.SelectMany(p => p.Plan.Commands), c => Trading.SystemCommands.Contains(Demo.ContractName(c)));
        Assert.DoesNotContain(proxy.Requests, r => r.Path.Contains("cost.adjust", StringComparison.Ordinal) || r.Path.Contains("production.adjust-cost", StringComparison.Ordinal));

        // The server's worker did cost, as inventory.costing.
        var adjusts = await api.History.FindActivityAsync(
            new NewDay.Kernel.TenantId(NewDay.Host.Identity.DevTenant.TenantId), run.Report.Company, new NewDay.Kernel.ActivityQuery { CommandName = "cost.adjust" }, 500, cancellationToken: Demo.Ct);
        Assert.NotEmpty(adjusts.Entries);
        Assert.All(adjusts.Entries, a => Assert.Equal(new NewDay.Kernel.Actor(Trading.CostingActor, NewDay.Kernel.ActorKind.System), a.Audit.Actor));

        // It waited for quiescence after setup and after every stock stage: between that stage's last plan and the next
        // plan, the proxy saw the quiescence reads (cost.pending) and the simulated period.close.
        var planIndex = proxy.Plans.Where(r => r.Committed == true).GroupBy(r => r.PlanId!.Value).ToDictionary(g => g.Key, g => g.Last().Index);
        var plans = run.Plans.Where(p => planIndex.ContainsKey(p.Plan.PlanId)).OrderBy(p => planIndex[p.Plan.PlanId]).ToArray();
        var stageEnds = plans.Select((p, i) => (Plan: p, Next: i + 1 < plans.Length ? plans[i + 1] : null))
            .Where(x => x.Next is not null && (x.Plan.Stage == DemoStage.Setup || x.Plan.Lane == Trading.StockLane) && x.Next.Lane != x.Plan.Lane)
            .ToArray();
        Assert.Contains(stageEnds, x => x.Plan.Stage == DemoStage.Setup);
        Assert.Contains(stageEnds, x => x.Plan.Lane == Trading.StockLane);
        foreach (var (plan, next) in stageEnds)
        {
            var from = planIndex[plan.Plan.PlanId];
            var to = planIndex[next!.Plan.PlanId];
            var between = proxy.Requests.Where(r => r.Index > from && r.Index < to).ToArray();
            Assert.True(between.Any(IsCostPendingRead), $"No wait for quiescence after {plan.Key} ({plan.Lane}, {plan.BusinessDate}).");
            Assert.True(between.Any(r => r.Method == "POST" && r.Path.Contains("simulate", StringComparison.Ordinal)), $"No simulated period.close after {plan.Key}.");
        }

        // Plan and ledger fingerprints equal local's (CA lines aggregated per date, account and party, 2.6).
        var expected = local.Run.AssertComplete().Report.Fingerprints!;
        Assert.Equal(expected.Plan, run.Report.Fingerprints?.Plan);
        Assert.Equal(expected.Ledger, run.Report.Fingerprints?.Ledger);
        Assert.Null(run.Report.Fingerprints?.State);
    }

    [Fact]
    public async Task DD93_a_server_whose_costing_service_is_stopped_stops_the_run_at_the_first_wait_with_costing_timeout()
    {
        // [SCENARIO] DD93, trading half: the host without its CostingService. The first wait is after setup (whose opening
        // stock needs costing); it polls for at most 120 s, then demo.costing-timeout with the pending items and locations.
        await using var api = await ApiHost.StartAsync(local.Postgres, services: RemoveCostingService);
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var run = await TargetRun.RunAsync(ApiRun(), target, Demo.Settings(environment: await api.TokensAsync()));

        watch.Stop();
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<NewDay.Kernel.TypedError>(run.Report.Error);
        Assert.Equal("demo.costing-timeout", error.Code);
        Assert.True(error.Args?.ContainsKey("pending") == true, "demo.costing-timeout has no arg pending: " + Demo.Canonical(error));
        var pending = error.Args!["pending"];
        Assert.Contains("cost.pending", pending, StringComparison.Ordinal);
        Assert.Matches("(CBL|PER|STO|OFF|CON|DSP)-\\d{3}", pending);
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(120), $"The wait gave up after {watch.Elapsed}, before 120 s.");

        // Nothing after setup was sent: no stock stage, no period.close.
        Assert.All(run.Plans, p => Assert.Equal(DemoStage.Setup, p.Stage));
        Assert.DoesNotContain(run.Sends, s => s.Plan.Lane == Trading.StockLane);
        Assert.DoesNotContain(run.Sends, s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "period.close" && Demo.Json(c).Date("start") >= Trading.Start));
        Assert.True(proxy.Requests.Where(IsCostPendingRead).Count() >= 100, "The generator did not poll cost.pending every 500 ms.");
    }

    private static void RemoveCostingService(IServiceCollection services)
    {
        foreach (var hosted in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name == "CostingService").ToArray())
        {
            services.Remove(hosted);
        }
    }
}
