using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Review m8 on PR #271 (ADR 0015 item 8: opportunities by expected close date, latest first, then name): reading the
/// whole key descending reversed the name too, so opportunities closing on the same day listed Z to A. Within one date
/// they list A to Z, across one-row pages and with a filter.
/// </summary>
public sealed class CrmOpportunityOrderReviewTests
{
    [Fact]
    public async Task m8_opportunities_closing_on_the_same_date_are_listed_by_name_A_to_Z_after_later_dates()
    {
        var kernel = NewKernel(NewCompanyContact());
        Given(
            kernel,
            TestContexts.Default,
            NewOpportunity(Guid.NewGuid()) with { Name = "zulu deal", ExpectedCloseDate = new DateOnly(2026, 12, 15) },
            NewOpportunity(Guid.NewGuid()) with { Name = "Alpha deal", ExpectedCloseDate = new DateOnly(2026, 12, 15) },
            NewOpportunity(Guid.NewGuid()) with { Name = "Late", ExpectedCloseDate = new DateOnly(2027, 1, 31) },
            NewOpportunity(Guid.NewGuid()) with { Name = "Mike deal", ExpectedCloseDate = new DateOnly(2026, 12, 15) },
            NewOpportunity(Guid.NewGuid()) with { Name = "Soon", ExpectedCloseDate = new DateOnly(2026, 11, 30) });

        var all = await PagedReadProbe.AllAsync<OpportunityListRow>(kernel, CrmReadNames.OpportunityList, null, 1, Ct);
        var filtered = await PagedReadProbe.AllAsync<OpportunityListRow>(
            kernel, CrmReadNames.OpportunityList, new Dictionary<string, string> { ["contactId"] = ContactK.ToString("D") }, 2, Ct);

        string[] expected = ["Late", "Alpha deal", "Mike deal", "zulu deal", "Soon"];
        Assert.Equal(expected, all.Select(r => r.Name));
        Assert.Equal(expected, filtered.Select(r => r.Name));
    }
}
