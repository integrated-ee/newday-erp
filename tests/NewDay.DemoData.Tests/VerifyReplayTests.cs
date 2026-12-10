namespace NewDay.DemoData.Tests;

/// <summary>
/// Review of PR #510, minor 7 (the skip paths: a category with no projection, a stream whose versions are not 1..n): V5 (spec 7, "Replay is identical") rebuilds every company stream. A stream it cannot
/// rebuild must not be skipped in silence: V5 fails, or names it in its findings. The test appends to the event table
/// directly (append is what the table allows) a company stream of a category no module owns, as an older
/// or foreign module would have left it. Own database. Needs Docker.
/// </summary>
public sealed class VerifyReplayTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    [Fact]
    public async Task V5_does_not_pass_in_silence_when_it_skips_a_company_stream()
    {
        var db = await DevDatabase.CreateAsync(postgres);
        await using var target = db.Target();
        var run = (await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings())).AssertComplete();

        // Baseline: on the untouched database V5 passes with nothing to report.
        var before = V5(await DemoGenerator.VerifyAsync(run.Options, target, Demo.Settings(), Demo.Ct));
        Assert.True(before.Passed, string.Join("; ", before.Findings));

        // A stream keyed by the company (E9: the company's streams are those whose key starts with its id) that no module
        // can rebuild: a copy of one of its company-keyed events (a known contract, so the store can read it) under a category no
        // module owns.
        var key = await db.ScalarAsync<string>("SELECT key FROM event WHERE company = @c AND key LIKE @p ORDER BY position LIMIT 1", ("c", run.Company), ("p", $"{run.Company:D}%"));
        var columns = (await db.RowsAsync(
                "SELECT column_name FROM information_schema.columns WHERE table_name = 'event' AND table_schema = current_schema() AND column_name NOT IN ('position', 'tx_id', 'category', 'key', 'version') ORDER BY ordinal_position"))
            .Select(r => (string)r[0]!)
            .ToArray();
        var list = string.Join(", ", columns);
        var inserted = await db.ScalarAsync<long>(
            $"INSERT INTO event (category, key, version, {list}) SELECT 'test-unknown', key, 1, {list} FROM event WHERE company = @c AND key = @k ORDER BY position LIMIT 1 RETURNING position",
            ("k", key),
            ("c", run.Company));
        Assert.True(inserted > 0);

        DemoVerifyReport report;
        try
        {
            report = await DemoGenerator.VerifyAsync(run.Options, target, Demo.Settings(), Demo.Ct);
        }
        catch (InvalidOperationException e)
        {
            Assert.Fail("verify threw instead of reporting the stream in V5: " + e.Message);
            throw;
        }

        var after = V5(report);
        Assert.True(
            !after.Passed || after.Findings.Count > 0,
            "V5 passed with no finding although the company stream test-unknown/" + key + " cannot be rebuilt: it was skipped in silence.");
    }

    [Fact]
    public async Task V5_fails_naming_a_company_stream_whose_versions_are_not_1_to_n()
    {
        // V5 rebuilds from the events of the commands in the company's activity list. A company-keyed stream of a
        // projected category with version 2 and no version 1 cannot be rebuilt: V5 fails and names it, with the count.
        var db = await DevDatabase.CreateAsync(postgres);
        await using var target = db.Target();
        var run = (await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings())).AssertComplete();

        var source = await db.RowsAsync("SELECT category, key FROM event WHERE company = @c AND key LIKE @p ORDER BY position LIMIT 1", ("c", run.Company), ("p", $"{run.Company:D}%"));
        var category = (string)Assert.Single(source)[0]!;
        var key = $"{run.Company:D}-gap";
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM event WHERE key = @k", ("k", key)));

        // A copy of that event (its command_id kept, so it is in the activity list's history) at version 2 of a new stream.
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

        var v5 = V5(await DemoGenerator.VerifyAsync(run.Options, target, Demo.Settings(), Demo.Ct));

        Assert.False(v5.Passed, "V5 passed although the stream " + category + "/" + key + " has version 2 and no version 1.");
        var findings = string.Join("\n", v5.Findings);
        Assert.Matches(new System.Text.RegularExpressions.Regex(@"(?<!\d)1 of \d+ company streams"), findings);
        Assert.Contains($"{category}/{key}", findings, StringComparison.Ordinal);
    }

    private static DemoCheckResult V5(DemoVerifyReport report) => Assert.Single(report.Checks, c => c.Id == "V5");
}
