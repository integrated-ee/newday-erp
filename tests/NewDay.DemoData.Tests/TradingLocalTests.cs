namespace NewDay.DemoData.Tests;

/// <summary>
/// The small trading run on <c>local</c> (PostgreSQL 17, Testcontainers): DD80–DD84 and DD86 on local, DD85's PostgreSQL
/// pair, and DD96's local half (V5 an ordinary check on local since #581: it passes, and with findings it fails). Needs Docker.
/// </summary>
[Collection(LocalTradingRunGroup.Name)]
public sealed class TradingLocalTests(LocalTradingRunFixture local, TradingRunFixture memory)
{
    private static void Passed(DemoVerifyReport verify, string id)
    {
        var check = Assert.Single(verify.Checks, c => c.Id == id);
        Assert.True(check.Passed, $"{id}: {string.Join("; ", check.Findings)}");
    }

    [Theory]
    [InlineData("V11")]
    [InlineData("V12")]
    [InlineData("V13")]
    [InlineData("V14")]
    [InlineData("V15")]
    [InlineData("V9")]
    [InlineData("smoke")]
    public void DD80_to_DD84_DD86_DD90_verify_passes_on_local(string id)
    {
        // [SCENARIO] DD80–DD84, DD86 (V9), DD90 on local, parallel 8.
        local.Run.AssertComplete();
        Passed(local.Verify, id);
    }

    [Fact]
    public async Task DD85_parallel_1_on_a_second_database_equals_parallel_8_and_memory()
    {
        // [SCENARIO] DD85, PostgreSQL pair: --parallel 8 (the fixture) and --parallel 1 on a second fresh database.
        var db = await DevDatabase.CreateAsync(local.Postgres);
        await using var target = db.Target();
        var one = (await TargetRun.RunAsync(LocalTradingRunFixture.LocalOptions(db, parallel: 1), target, Demo.Settings())).AssertComplete();

        var eight = local.Run.AssertComplete().Report.Fingerprints!;
        Assert.Equal(eight, one.Report.Fingerprints);
        Assert.Equal(memory.Run.AssertComplete().Report.Fingerprints, one.Report.Fingerprints);
        Assert.NotNull(one.Report.Fingerprints?.State);
    }

    [Fact]
    public async Task DD86_on_local_cost_adjust_is_only_the_worker_s_and_no_close_was_refused()
    {
        // [SCENARIO] DD86, local half: the activity log (audit table) of the company.
        var run = local.Run.AssertComplete();
        var audit = await local.Db.AuditAsync(run.Company);
        var adjusts = audit.Where(a => a.CommandName == "cost.adjust").ToArray();
        Assert.NotEmpty(adjusts);
        Assert.All(adjusts, a => Assert.Equal((Trading.CostingActor, "system"), (a.ActorId, a.ActorKind)));
        var planIds = run.Plans.Select(p => p.Plan.PlanId).ToHashSet();
        Assert.All(adjusts, a => Assert.DoesNotContain(a.PlanId, planIds));
        Assert.DoesNotContain(run.Plans.SelectMany(p => p.Plan.Commands), c => Trading.SystemCommands.Contains(Demo.ContractName(c)));
        Assert.All(run.Executions.Where(s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "period.close")), s => Assert.True(s.Result.Committed));

        // The same costing batches as on memory: the workers' ids derive from what they cover.
        Assert.Equal(
            Trading.CostingAudit(memory.Run.AssertComplete()).Select(a => a.CommandId).Order(),
            adjusts.Select(a => a.CommandId).Order());
    }

    [Fact]
    public async Task DD96_on_local_with_Today_Monday_30_November_V5_passes_as_an_ordinary_check_and_V11_to_V15_pass()
    {
        // [SCENARIO] DD96, local half, after #581: Today Mon 30 Nov 2026. V5 on local replays the company's events in commit
        // order across streams, as memory does, so it is an ordinary check: no findings, status passed. Nothing is exempt:
        // a stream the rebuild cannot rebuild fails V5 (status failed) and the verification.
        var db = await DevDatabase.CreateAsync(local.Postgres);
        await using var target = db.Target();
        var monday = new DateOnly(2026, 11, 30);
        Assert.Equal(DayOfWeek.Monday, monday.DayOfWeek);

        var run = (await TargetRun.RunAsync(LocalTradingRunFixture.LocalOptions(db, parallel: 4, today: monday), target, Demo.Settings())).AssertComplete();

        var verify = run.Report.Verification;
        Assert.NotNull(verify);
        var v5 = Assert.Single(verify.Checks, c => c.Id == "V5");
        Assert.True(v5.Passed && v5.Findings.Count == 0, "V5 on local: " + string.Join("; ", v5.Findings));
        Assert.Equal("passed", v5.Status);
        foreach (var id in new[] { "V11", "V12", "V13", "V14", "V15" })
        {
            Passed(verify, id);
        }

        Assert.True(verify.Passed, string.Join("; ", verify.Checks.Where(c => !c.Passed).SelectMany(c => c.Findings.Select(f => $"{c.Id}: {f}"))));

        // No exemption left for a stock scenario on local: a company stream of a projected category at version 2 with no
        // version 1 (a copy of the company's first company-keyed event, as VerifyReplayTests does) cannot be rebuilt.
        var source = await db.RowsAsync("SELECT category, key FROM event WHERE company = @c AND key LIKE @p ORDER BY position LIMIT 1", ("c", run.Company), ("p", $"{run.Company:D}%"));
        var category = (string)Assert.Single(source)[0]!;
        var key = $"{run.Company:D}-gap";
        var columns = (await db.RowsAsync(
                "SELECT column_name FROM information_schema.columns WHERE table_name = 'event' AND table_schema = current_schema() AND column_name NOT IN ('position', 'tx_id', 'key', 'version') ORDER BY ordinal_position"))
            .Select(r => (string)r[0]!)
            .ToArray();
        var list = string.Join(", ", columns);
        _ = await db.ScalarAsync<long>(
            $"INSERT INTO event (key, version, {list}) SELECT @k, 2, {list} FROM event WHERE company = @c AND category = @g ORDER BY position LIMIT 1 RETURNING position",
            ("k", key),
            ("c", run.Company),
            ("g", category));

        var broken = await DemoGenerator.VerifyAsync(run.Options, target, Demo.Settings(), Demo.Ct);
        var failed = Assert.Single(broken.Checks, c => c.Id == "V5");
        Assert.False(failed.Passed, $"V5 on local passed although the stream {category}/{key} has version 2 and no version 1 (the #581 exemption is gone).");
        Assert.Equal("failed", failed.Status);
        Assert.Contains($"{category}/{key}", string.Join("\n", failed.Findings), StringComparison.Ordinal);
        Assert.False(broken.Passed, "The verification passed although V5 failed.");
    }
}
