using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.ChartOfAccountsGiven;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/list-usability-2.md LV21-LV23 (#364): the chart of accounts searched by number and name, filtered by
/// category, blocked and direct posting, and sorted by number or name. The chart: 1000 Cash, 1200 Receivables (no direct
/// posting), 1210 Doubtful receivables, 2100 Payables (no direct posting), 2410 VAT payable (blocked), 2800 Share
/// capital, 3000 Revenue, 4000 Purchases; another company's accounts never show.
/// </summary>
public sealed class ListUsabilityAccountTests
{
    private static InMemoryKernel Accounts()
    {
        var kernel = NewKernel();
        Given(kernel, new UpdateAccount(Id(), "2410", Blocked: true));
        return kernel;
    }

    private static string[] Numbers(InMemoryKernel kernel, string? q = null, string? sort = null, params (string Name, string Value)[] filters)
    {
        var query = Assert.Single(kernel.Catalog.Queries, x => x.Name == FinanceReadNames.AccountList);
        var request = new QueryRequest(filters.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal), null, 3)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
        };
        var numbers = new List<string>();
        for (var guard = 0; guard < 100; guard++)
        {
            var page = query.Read(Scope(kernel), request, Ct).GetAwaiter().GetResult();
            numbers.AddRange(page.Rows.Cast<AccountListRow>().Select(r => r.No));
            if (page.Next is null)
            {
                return [.. numbers];
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("account.list did not end.");
    }

    [Fact]
    public void LV21_the_chart_searches_number_prefixes_and_name_word_starts()
    {
        // [SCENARIO] LV21.
        var kernel = Accounts();

        Assert.Equal(["1200", "1210"], Numbers(kernel, q: "receiv"));
        Assert.Equal(["1200", "1210"], Numbers(kernel, q: "12"));
        Assert.Equal(["2410"], Numbers(kernel, q: "VAT"));
        Assert.Equal(["2800"], Numbers(kernel, q: "capital"));
        Assert.Empty(Numbers(kernel, q: "eivables"));
        Assert.Equal(Chart, Numbers(kernel, q: "  "));
    }

    [Fact]
    public void LV22_the_chart_filters_by_category_blocked_and_direct_posting()
    {
        // [SCENARIO] LV22.
        var kernel = Accounts();

        Assert.Equal(["2100", "2410"], Numbers(kernel, filters: ("category", "liability")));
        Assert.Equal(["2410"], Numbers(kernel, filters: ("blocked", "true")));
        Assert.Equal(["1000", "1200", "1210", "2100", "2800", "3000", "4000"], Numbers(kernel, filters: ("blocked", "false")));
        Assert.Equal(["1200", "2100"], Numbers(kernel, filters: ("directPosting", "false")));
        Assert.Equal(["2100"], Numbers(kernel, filters: [("category", "liability"), ("directPosting", "false")]));
        Assert.Equal(["1200", "1210"], Numbers(kernel, q: "receiv", filters: ("category", "asset")));
    }

    [Fact]
    public void LV23_the_chart_sorts_by_name_and_by_number_descending()
    {
        // [SCENARIO] LV23: by name upper-cased ordinal, then number; -name the exact reverse; -no by number descending.
        var kernel = Accounts();
        string[] byName = ["1000", "1210", "2100", "4000", "1200", "3000", "2800", "2410"];

        Assert.Equal(Chart, Numbers(kernel));
        Assert.Equal(byName, Numbers(kernel, sort: "name"));
        Assert.Equal(byName.Reverse(), Numbers(kernel, sort: "-name"));
        Assert.Equal(Chart.Reverse(), Numbers(kernel, sort: "-no"));
        Assert.Equal(Chart, Numbers(kernel, sort: "no"));
    }
}
