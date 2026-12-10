using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The small manufacturing run over <c>api</c> (docs/specs/demo-data.md 1.2, 2.5, 4b.6, 9.9, 9.10): DD113 (the server's
/// costing services cost, the generator waits after every stock stage; fingerprints equal), DD93's manufacturing half (the
/// production costing service stopped), DD115 (a refused planning read) and DD120's api half (resume reads the stored sets,
/// not <c>planning.proposals</c>). Needs Docker.
/// </summary>
[Collection(LocalManufacturingRunGroup.Name)]
public sealed class ManufacturingApiTests(LocalManufacturingRunFixture local, ManufacturingRunFixture memory)
{
    private static DemoOptions ApiRun() => Manufacturing.SmallRun() with { Target = DemoTargetKind.Api, Url = new Uri("http://localhost/") };

    private static bool IsPlanningRead(string path) => path.EndsWith("/queries/planning.proposals", StringComparison.Ordinal);

    private static bool IsSetRecord(string path) => path.Contains("/records/planning-proposal-set/", StringComparison.Ordinal);

    [Fact]
    public async Task DD113_over_api_the_server_costs_the_generator_waits_after_every_stock_stage_and_the_fingerprints_equal()
    {
        // [SCENARIO] DD113, api leg.
        await using var api = await ApiHost.StartAsync(local.Postgres);
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = (await TargetRun.RunAsync(ApiRun(), target, Demo.Settings(environment: await api.TokensAsync()))).AssertComplete();

        Assert.DoesNotContain(run.Plans.SelectMany(p => p.Plan.Commands), c => Trading.SystemCommands.Contains(Demo.ContractName(c)));
        Assert.DoesNotContain(proxy.Requests, r => r.Path.Contains("production.adjust-cost", StringComparison.Ordinal) || r.Path.Contains("production.settle-variances", StringComparison.Ordinal));
        Assert.Contains(proxy.Requests, r => IsPlanningRead(r.Path));

        var settled = await api.History.FindActivityAsync(new TenantId(NewDay.Host.Identity.DevTenant.TenantId), run.Report.Company, new ActivityQuery { CommandName = "production.settle-variances" }, 500, cancellationToken: Demo.Ct);
        Assert.NotEmpty(settled.Entries);
        Assert.All(settled.Entries, a => Assert.Equal(new Actor(Manufacturing.CostingActor, ActorKind.System), a.Audit.Actor));

        // After every stock stage, before the next plan: the quiescence reads (cost.pending, production.wip) and a simulated close.
        var planIndex = proxy.Plans.Where(r => r.Committed == true).GroupBy(r => r.PlanId!.Value).ToDictionary(g => g.Key, g => g.Last().Index);
        var plans = run.Plans.Where(p => planIndex.ContainsKey(p.Plan.PlanId)).OrderBy(p => planIndex[p.Plan.PlanId]).ToArray();
        var stockEnds = plans.Select((p, i) => (Plan: p, Next: i + 1 < plans.Length ? plans[i + 1] : null))
            .Where(x => x.Next is not null && x.Plan.Lane == Trading.StockLane && x.Next.Lane != Trading.StockLane).ToArray();
        Assert.NotEmpty(stockEnds);
        foreach (var (plan, next) in stockEnds)
        {
            var between = proxy.Requests.Where(r => r.Index > planIndex[plan.Plan.PlanId] && r.Index < planIndex[next!.Plan.PlanId]).ToArray();
            Assert.True(between.Any(r => r.Path.Contains("cost.pending", StringComparison.Ordinal)), $"No cost.pending read after the stock stage of {plan.BusinessDate}.");
            Assert.True(between.Any(r => r.Path.Contains("production.wip", StringComparison.Ordinal)), $"No production.wip read after the stock stage of {plan.BusinessDate}.");
            Assert.True(between.Any(r => r.Method == "POST" && r.Path.Contains("simulate", StringComparison.Ordinal)), $"No simulated period.close after {plan.BusinessDate}.");
        }

        var expected = memory.Run.AssertComplete().Report.Fingerprints!;
        Assert.Equal(expected.Plan, run.Report.Fingerprints?.Plan);
        Assert.Equal(expected.Ledger, run.Report.Fingerprints?.Ledger);
        Assert.Equal(local.Run.AssertComplete().Report.Fingerprints?.Plan, run.Report.Fingerprints?.Plan);
    }

    [Fact]
    public async Task DD93_a_server_whose_production_costing_service_is_stopped_stops_at_the_first_wait_after_a_release_or_consumption()
    {
        // [SCENARIO] DD93, manufacturing half (erratum DME15 as amended by #596; manufacturing.md A2 / MF289): only
        // ProductionCostingService stopped. production.wip lists an order from its release with costPending true until the
        // worker applies the release row, so the run stops at the first wait after a stock stage with a release or a
        // consumption, naming an order released or consumed that day and production.cost-pending.
        var baselineRun = memory.Run.AssertComplete();
        var baseline = ProductionBook.Of(baselineRun.Kernel.Log);
        var day = baselineRun.Plans
            .Where(p => p.Lane == Trading.StockLane && p.Plan.Commands.Any(c => Demo.ContractName(c) is "production.release-order" or "production.post-consumption"))
            .Min(p => p.BusinessDate);
        var ordersThatDay = baseline.Orders.Values
            .Where(o => o.ReleasedOn == day || o.Postings.Any(p => p.Kind == "consumption" && p.Date == day))
            .Select(o => o.No)
            .ToArray();
        Assert.NotEmpty(ordersThatDay);
        await using var api = await ApiHost.StartAsync(local.Postgres, services: s =>
        {
            foreach (var d in s.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name == "ProductionCostingService").ToArray())
            {
                s.Remove(d);
            }
        });
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var run = await TargetRun.RunAsync(ApiRun(), target, Demo.Settings(environment: await api.TokensAsync()));

        watch.Stop();
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<TypedError>(run.Report.Error);
        Assert.Equal("demo.costing-timeout", error.Code);
        var pending = error.Args!["pending"];
        Assert.Contains("production.cost-pending", pending, StringComparison.Ordinal);
        Assert.True(ordersThatDay.Any(no => pending.Contains(no, StringComparison.Ordinal)), $"pending '{pending}' names none of the orders released or consumed on {day}: {string.Join(", ", ordersThatDay)}.");
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(120), $"The wait gave up after {watch.Elapsed}.");

        // Nothing after that day's stock stage was sent.
        Assert.Contains(run.Plans, p => p.BusinessDate == day && p.Lane == Trading.StockLane);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate > day);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate == day && s.Plan.Stage is DemoStage.Bank or DemoStage.Close);
    }

    [Fact]
    public async Task DD115_a_refused_planning_read_stops_the_run_with_planning_read_refused_on_Start_s_first_working_day()
    {
        // [SCENARIO] DD115, api (erratum DME4): the read's route answers 400, which takes the same path as the 21st item of
        // the memory and local halves (ManufacturingPlanningScopeTests, ManufacturingLocalTests): demo.planning-read-refused
        // with the read's errors, and nothing of that day's stock stage after the read.
        await using var api = await ApiHost.StartAsync(local.Postgres);
        var failing = new FailingRoute(api.Host.App.GetTestServer().CreateHandler(), r => IsPlanningRead(r.RequestUri!.AbsolutePath), HttpStatusCode.BadRequest);
        using var proxy = new Proxy(failing);
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiRun(), target, Demo.Settings(environment: await api.TokensAsync()));

        Assert.True(failing.Hits >= 1, "The planning read was never made.");
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<TypedError>(run.Report.Error);
        Assert.Equal("demo.planning-read-refused", error.Code);
        Assert.Contains("test.route-failed", Demo.Canonical(error), StringComparison.Ordinal);
        Assert.DoesNotContain(run.Sends, s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "planning.save-proposals"));
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate > Manufacturing.Start);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate == Manufacturing.Start && (s.Plan.Stage is DemoStage.Bank or DemoStage.Close
            || s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) is "production.release-order" or "production.post-consumption" or "sales.create-order")));
    }

    [Fact]
    public async Task DD120_over_api_the_rerun_reads_the_stored_sets_and_no_planning_proposals_for_the_days_already_planned()
    {
        // [SCENARIO] DD120, api half.
        var lastStock = Trading.StockPlans(memory.Run.AssertComplete().Plans).Last(p => p.BusinessDate == Manufacturing.CancelDay).Key;
        await using var api = await ApiHost.StartAsync(local.Postgres);
        var tokens = await api.TokensAsync();
        int committedFirst;
        using (var firstProxy = api.Proxy())
        using (var firstTarget = ApiHost.Target(firstProxy))
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Demo.Ct);
            DemoPlanInterceptor stop = async (plan, mode, next, ct) =>
            {
                var result = await next(plan, mode, ct);
                if (mode == ExecutionMode.Execute && result.Committed && plan.Key == lastStock)
                {
                    await cancel.CancelAsync();
                }

                return result;
            };
            var first = await TargetRun.RunAsync(ApiRun(), firstTarget, Demo.Settings(environment: tokens), stop, cancel.Token);
            Assert.Equal(DemoRunStatus.Cancelled, first.Report.Status);
            committedFirst = first.Committed.Count;
        }

        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);
        var second = (await TargetRun.RunAsync(ApiRun(), target, Demo.Settings(environment: tokens))).AssertComplete();

        var firstNew = proxy.Plans.First(r => r.Committed == true && r.Duplicate == false).Index;
        Assert.DoesNotContain(proxy.Requests, r => IsPlanningRead(r.Path) && r.Index < firstNew);
        var setReads = proxy.Requests.Where(r => IsSetRecord(r.Path) && r.Index < firstNew).Select(r => r.Path).Distinct(StringComparer.Ordinal).ToArray();
        var setsBefore = memory.Run.Plans.Where(p => p.BusinessDate <= Manufacturing.CancelDay && p.Plan.Commands.Any(c => Demo.ContractName(c) == "planning.save-proposals")).Select(p => Manufacturing.SetId(p.BusinessDate)).ToArray();
        Assert.NotEmpty(setsBefore);
        Assert.All(setsBefore, id => Assert.Contains(setReads, p => p.EndsWith("/" + id, StringComparison.Ordinal)));
        Assert.All(second.Executions.Take(committedFirst), s => Assert.True(s.Result.Duplicate, $"Plan {s.Plan.Key} was not a duplicate."));
        Assert.Equal(memory.Run.Report.Fingerprints!.Plan, second.Report.Fingerprints?.Plan);
        Assert.Equal(memory.Run.Report.Fingerprints!.Ledger, second.Report.Fingerprints?.Ledger);
    }
}
