using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// docs/specs/list-usability-2.md LV38 (#364): the schedule list searched by code and name, filtered by enabled (yes/no)
/// and sorted by code or name.
/// </summary>
public sealed class ListUsabilityScheduleTests
{
    private static SchedulingKit Schedules() =>
        new SchedulingKit().Given(
            new CreateSchedule(Guid.NewGuid(), "exchange-rates", "Exchange rates", [DepositStep()], WeekdaysAt17Berlin),
            new CreateSchedule(Guid.NewGuid(), "month-end", "Month end", [DepositStep()], WeekdaysAt17Berlin),
            new PauseSchedule(Guid.NewGuid(), "month-end"));

    private static string[] Codes(SchedulingKit kit, string? q = null, string? sort = null, string? enabled = null)
    {
        var query = Assert.Single(kit.Catalog.Queries, x => x.Name == ScheduleReadNames.List);
        var request = new QueryRequest(enabled is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["enabled"] = enabled }, null, 1)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
        };
        var codes = new List<string>();
        for (var guard = 0; guard < 100; guard++)
        {
            var page = query.Read(new ReadScope(Tenant, Company, kit.Kernel, kit.Kernel, kit.Kernel.Explainer()), request, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            codes.AddRange(page.Rows.Cast<ScheduleListRow>().Select(r => r.Code));
            if (page.Next is null)
            {
                return [.. codes];
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("schedule.list did not end.");
    }

    [Fact]
    public void LV38_schedules_by_enabled_search_and_sort()
    {
        // [SCENARIO] LV38: exchange-rates (enabled) and month-end (paused).
        var kit = Schedules();

        Assert.Equal(["exchange-rates", "month-end"], Codes(kit));
        Assert.Equal(["month-end"], Codes(kit, enabled: "false"));
        Assert.Equal(["exchange-rates"], Codes(kit, enabled: "true"));
        Assert.Equal(["month-end"], Codes(kit, q: "month"));
        Assert.Equal(["exchange-rates"], Codes(kit, q: "rates"));
        Assert.Equal(["month-end", "exchange-rates"], Codes(kit, sort: "-code"));
        Assert.Equal(["exchange-rates", "month-end"], Codes(kit, sort: "name"));
    }
}
