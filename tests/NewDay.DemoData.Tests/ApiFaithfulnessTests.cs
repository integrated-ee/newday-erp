namespace NewDay.DemoData.Tests;

/// <summary>
/// DD15 and DD24 in one run (docs/specs/demo-data.md 2.6, 9.2, 9.3): the small run over <c>api</c> through a proxy that
/// drops the connection after plan 30 committed and answers a later plan with 503, compared with the small run on
/// <c>local</c> and on <c>memory</c>. The faults change nothing, so one run proves both scenarios. Needs Docker.
/// </summary>
[Collection(LocalSmallRunGroup.Name)]
public sealed class ApiFaithfulnessTests(LocalSmallRunFixture local, SmallRunFixture memory)
{
    [Fact]
    public async Task DD15_DD24_api_through_a_faulty_proxy_gives_the_plans_ledger_and_outcomes_of_local()
    {
        // [SCENARIO] DD24: the 30th committed plan's answer is lost (connection dropped after commit); the 40th POST /plans
        // is answered 503 without reaching the server. Both are retried with the same ids.
        await using var api = await ApiHost.StartAsync(local.Postgres);
        Guid? dropped = null;
        Guid? unavailable = null;
        var plansSeen = 0;
        var gate = new Lock();
        using var proxy = api.Proxy((method, path, planId, committed) =>
        {
            if (method != "POST" || path != "/plans" || planId is null)
            {
                return Proxy.Action.Forward;
            }

            lock (gate)
            {
                plansSeen++;
                // Under --parallel 4 the count can pass 29 between two plans: fire once, the first time it reaches 29.
                if (dropped is null && committed >= 29)
                {
                    dropped = planId;
                    return Proxy.Action.ForwardThenDrop;
                }

                if (unavailable is null && dropped is not null && planId != dropped && plansSeen >= 40)
                {
                    unavailable = planId;
                    return Proxy.Action.Answer503;
                }
            }

            return Proxy.Action.Forward;
        });
        using var target = ApiHost.Target(proxy);

        var run = (await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: await api.TokensAsync()))).AssertComplete();

        Assert.NotNull(dropped);
        Assert.NotNull(unavailable);
        var droppedRequests = proxy.Plans.Where(r => r.PlanId == dropped).ToArray();
        Assert.Equal(2, droppedRequests.Length);
        Assert.Equal((true, false), (droppedRequests[0].Committed, droppedRequests[0].Duplicate));
        Assert.Equal((true, true), (droppedRequests[1].Committed, droppedRequests[1].Duplicate));
        var unavailableRequests = proxy.Plans.Where(r => r.PlanId == unavailable).ToArray();
        Assert.Equal(2, unavailableRequests.Length);
        Assert.False(unavailableRequests[0].Forwarded);
        Assert.Equal((true, true, false), (unavailableRequests[1].Forwarded, unavailableRequests[1].Committed, unavailableRequests[1].Duplicate));
        var droppedPlan = Assert.Single(run.Plans, p => p.Plan.PlanId == dropped);
        var audit = await api.History.FindAuditAsync(new NewDay.Kernel.TenantId(NewDay.Host.Identity.DevTenant.TenantId), droppedPlan.Plan.Commands.Select(c => c.CommandId).ToArray(), Demo.Ct);
        Assert.Equal(droppedPlan.Plan.Commands.Count, audit.Count);

        // [SCENARIO] DD15: equal plan and ledger fingerprints (no state fingerprint over api), and every plan's outcome.
        var expected = local.Run.AssertComplete().Report.Fingerprints!;
        Assert.Equal(expected.Plan, run.Report.Fingerprints?.Plan);
        Assert.Equal(expected.Ledger, run.Report.Fingerprints?.Ledger);
        Assert.Equal(memory.Run.AssertComplete().Report.Fingerprints!.Ledger, run.Report.Fingerprints?.Ledger);
        Assert.Null(run.Report.Fingerprints?.State);
        Assert.Equal(local.Run.Plans.Select(p => p.Plan.PlanId).Order(), run.Plans.Select(p => p.Plan.PlanId).Distinct().Order());
        var localOutcomes = local.Run.Outcomes;
        var apiOutcomes = run.Outcomes;
        Assert.Equal(localOutcomes.Keys.Order(), apiOutcomes.Keys.Order());
        Assert.All(localOutcomes, o => Assert.Equal(o.Value, apiOutcomes[o.Key]));
    }
}
