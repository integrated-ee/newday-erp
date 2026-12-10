namespace NewDay.DemoData.Tests;

/// <summary>
/// The small manufacturing run on <c>local</c> (PostgreSQL 17, Testcontainers, <c>--parallel 8</c>): DD103–DD105, DD108,
/// DD110, DD117 on local, DD113's PostgreSQL leg and DD96's local half (V5 an ordinary check since #581). Needs Docker.
/// </summary>
[Collection(LocalManufacturingRunGroup.Name)]
public sealed class ManufacturingLocalTests(LocalManufacturingRunFixture local, ManufacturingRunFixture memory)
{
    [Theory]
    [InlineData("V9")]
    [InlineData("V11")]
    [InlineData("V12")]
    [InlineData("V13")]
    [InlineData("V14")]
    [InlineData("V15")]
    [InlineData("V16")]
    [InlineData("V17")]
    [InlineData("V18")]
    [InlineData("V19")]
    [InlineData("smoke")]
    public void DD103_to_DD105_DD108_DD110_DD117_verify_passes_on_local(string id)
    {
        // [SCENARIO] DD103, DD104, DD105 (V14), DD108, DD110, DD117 on local, parallel 8.
        local.Run.AssertComplete();
        var check = Assert.Single(local.Verify.Checks, c => c.Id == id);
        Assert.True(check.Passed, $"{id}: {string.Join("; ", check.Findings)}");
    }

    [Fact]
    public void DD96_on_local_V5_passes_as_an_ordinary_check_and_the_verification_passes()
    {
        // [SCENARIO] DD96 for the small manufacturing run, after #581: V5 on local replays in commit order across streams,
        // so it is an ordinary check with no findings and the status passed (no reported status).
        var verify = local.Run.AssertComplete().Report.Verification;
        Assert.NotNull(verify);
        var v5 = Assert.Single(verify.Checks, c => c.Id == "V5");
        Assert.True(v5.Passed && v5.Findings.Count == 0, "V5 on local: " + string.Join("; ", v5.Findings));
        Assert.Equal("passed", v5.Status);
        var again = Assert.Single(local.Verify.Checks, c => c.Id == "V5");
        Assert.True(again.Passed && again.Findings.Count == 0, "V5 on the fixture's own verify: " + string.Join("; ", again.Findings));
        Assert.True(verify.Passed, string.Join("; ", verify.Checks.Where(c => !c.Passed).SelectMany(c => c.Findings.Select(f => $"{c.Id}: {f}"))));
    }

    [Fact]
    public async Task DD115_on_local_a_21st_product_in_the_scope_stops_the_run_with_planning_read_refused_on_Start_s_first_working_day()
    {
        // [SCENARIO] DD115, local: the add-on of erratum DME4 on a fresh dev database.
        var db = await DevDatabase.CreateAsync(local.Postgres);
        await using var target = db.Target();
        var module = new PlanningScopeModule();

        var run = await TargetRun.RunAsync(
            PlanningScopeModule.Options(LocalManufacturingRunFixture.LocalOptions(db, parallel: 8)), target, PlanningScopeModule.Configure(module)(Demo.Settings()));

        PlanningScopeModule.AssertRefused(run.Report, run.Sends, module);
    }

    [Fact]
    public void DD113_local_with_parallel_8_equals_memory_in_plan_ledger_and_state()
    {
        // [SCENARIO] DD113, PostgreSQL leg: every planning read gave the same proposals (plan fingerprint), and the state
        // fingerprints of memory and local are equal.
        var fingerprints = local.Run.AssertComplete().Report.Fingerprints;
        Assert.NotNull(fingerprints?.State);
        Assert.Equal(memory.Run.AssertComplete().Report.Fingerprints, fingerprints);
        Assert.Equal(
            memory.Run.CommandsNamed("planning.save-proposals").Select(s => Demo.Canonical(s)),
            local.Run.Log.CommandsNamed("planning.save-proposals").Select(s => Demo.Canonical(s)));
    }

    [Fact]
    public async Task DD105_on_local_production_costing_is_only_manufacturing_costing_with_the_ids_memory_derives()
    {
        // [SCENARIO] DD105, local half: the activity log (audit table) of the company.
        var run = local.Run.AssertComplete();
        var audit = await local.Db.AuditAsync(run.Company);
        var production = audit.Where(a => a.CommandName is "production.adjust-cost" or "production.settle-variances").ToArray();
        Assert.NotEmpty(production);
        Assert.All(production, a => Assert.Equal((Manufacturing.CostingActor, "system"), (a.ActorId, a.ActorKind)));
        Assert.All(audit.Where(a => a.CommandName == "cost.adjust"), a => Assert.Equal((Trading.CostingActor, "system"), (a.ActorId, a.ActorKind)));
        var planIds = run.Plans.Select(p => p.Plan.PlanId).ToHashSet();
        Assert.All(production, a => Assert.DoesNotContain(a.PlanId, planIds));
        Assert.Equal(
            Manufacturing.CostingAudit(memory.Run.AssertComplete()).Select(a => a.CommandId).Order(),
            production.Select(a => a.CommandId).Order());
        Assert.All(run.Executions.Where(s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "period.close")), s => Assert.True(s.Result.Committed));
    }
}
