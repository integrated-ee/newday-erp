using System.Text.Json;

namespace NewDay.DemoData.Tests;

/// <summary>
/// #581: V5 on <c>local</c> (docs/specs/demo-data.md 7, "Replay is identical") rebuilds the company's state by replaying
/// its events in log (commit) order across streams, as <c>memory</c>'s <c>ReplayAssert</c> does. A projection fed by
/// several streams (<c>projects.unbilled</c>, built from the <c>projects.entry</c> streams and listed in approval order)
/// then rebuilds identically even when the entries were approved in another order than they were recorded in. Own
/// database. Needs Docker.
/// </summary>
public sealed class LocalReplayOrderTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    /// <summary>Monday 7 Dec 2026: after the 1 Dec billing day, so the week of 30 Nov – 4 Dec is approved and not yet invoiced.</summary>
    private static readonly DateOnly Monday = new(2026, 12, 7);

    [Fact]
    public async Task V5_on_local_passes_when_a_project_holds_approved_uninvoiced_entries_approved_out_of_recording_order()
    {
        Assert.Equal(DayOfWeek.Monday, Monday.DayOfWeek);
        var db = await DevDatabase.CreateAsync(postgres);
        await using var target = db.Target();

        var run = (await TargetRun.RunAsync(db.SmallRun() with { Today = Monday }, target, Demo.Settings())).AssertComplete();

        // Precondition (so the test cannot pass vacuously): some project holds two or more approved, uninvoiced entries
        // whose approval order differs from their recording order. A rebuild that seeds stream by stream lists them in
        // recording order; the stored list is in approval order.
        var unbilled = await UnbilledByProjectAsync(db, run.Company);
        var interleaved = unbilled
            .Where(p => p.Value.Count >= 2 && !p.Value.OrderBy(e => e.Approved).Select(e => e.Entry).SequenceEqual(p.Value.OrderBy(e => e.Recorded).Select(e => e.Entry)))
            .Select(p => p.Key)
            .ToArray();
        Assert.True(
            interleaved.Length > 0,
            "Precondition: no project has two or more approved, uninvoiced entries approved in another order than recorded. Projects with unbilled entries: "
            + string.Join(", ", unbilled.Select(p => $"{p.Key} ({p.Value.Count})")));

        var verify = run.Report.Verification;
        Assert.NotNull(verify);
        var v5 = Assert.Single(verify.Checks, c => c.Id == "V5");
        Assert.True(
            v5.Passed && v5.Findings.Count == 0,
            $"V5 on local with unbilled entries approved out of recording order (projects {string.Join(", ", interleaved)}): " + string.Join("; ", v5.Findings));
        Assert.Equal("passed", v5.Status);
        Assert.NotNull(run.Report.Fingerprints?.State);

        // verify on its own (not only the one generate ran) gives the same.
        var again = Assert.Single((await DemoGenerator.VerifyAsync(run.Options, target, Demo.Settings(), Demo.Ct)).Checks, c => c.Id == "V5");
        Assert.True(again.Passed && again.Findings.Count == 0, "V5 on a second verify: " + string.Join("; ", again.Findings));
    }

    /// <summary>
    /// Per project, the entries that are approved, not reversed and not invoiced (or uninvoiced again by a credit), with the
    /// log positions of their recording and of their approval, read from the event table.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, IReadOnlyList<(Guid Entry, long Recorded, long Approved)>>> UnbilledByProjectAsync(DevDatabase db, Guid company)
    {
        var rows = await db.RowsAsync(
            "SELECT position, contract_name, data::text FROM event WHERE company = @c AND contract_name IN "
            + "('project-entry.time-recorded', 'project-entry.expense-recorded', 'project-entry.approved', 'project-entry.reversed', 'project.invoiced', 'project.invoice-credited') "
            + "ORDER BY position",
            ("c", company));

        var recorded = new Dictionary<Guid, long>();
        var approved = new Dictionary<Guid, (string Project, long Position)>();
        var open = new HashSet<Guid>();
        foreach (var row in rows)
        {
            var position = (long)row[0]!;
            var data = JsonDocument.Parse((string)row[2]!).RootElement;
            switch ((string)row[1]!)
            {
                case "project-entry.time-recorded" or "project-entry.expense-recorded":
                    recorded[data.Id("entryId")] = position;
                    break;
                case "project-entry.approved":
                    approved[data.Id("entryId")] = (data.Str("projectCode"), position);
                    open.Add(data.Id("entryId"));
                    break;
                case "project-entry.reversed":
                    open.Remove(data.Id("entryId"));
                    break;
                case "project.invoiced":
                    open.ExceptWith(data.Ids("entryIds"));
                    break;
                case "project.invoice-credited":
                    open.UnionWith(data.Ids("entryIds").Where(approved.ContainsKey));
                    break;
            }
        }

        return open
            .Where(recorded.ContainsKey)
            .GroupBy(e => approved[e].Project, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<(Guid, long, long)>)g.Select(e => (e, recorded[e], approved[e].Position)).ToArray(),
                StringComparer.Ordinal);
    }
}
