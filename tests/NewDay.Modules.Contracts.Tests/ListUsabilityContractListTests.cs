using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// docs/specs/list-usability-2.md LV30 and LV31 (#364): the contract list searched by code, description and customer,
/// filtered by customer and billing interval, by a start date range, and sorted by code, customer or start date.
/// </summary>
public sealed class ListUsabilityContractListTests
{
    private static QueryRequest Request(int limit, string? q = null, string? sort = null, IReadOnlyDictionary<string, string>? filters = null, (DateOnly? From, DateOnly? To)? start = null) =>
        new(filters ?? new Dictionary<string, string>(), null, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
            Ranges = start is { } s ? new Dictionary<string, QueryRange> { ["startDate"] = new(s.From, s.To) } : new Dictionary<string, QueryRange>(),
        };

    private static Dictionary<string, string> Filters(params (string Name, string? Value)[] filters) =>
        filters.Where(f => f.Value is not null).ToDictionary(f => f.Name, f => f.Value!, StringComparer.Ordinal);

    private static List<ContractListRow> All(InMemoryKernel kernel, QueryRequest request)
    {
        var definition = Assert.Single(kernel.Catalog.Queries, x => x.Name == ContractReadNames.ContractList);
        var rows = new List<ContractListRow>();
        for (var guard = 0; guard < 10_000; guard++)
        {
            var page = definition.Read(PagedReadProbe.Scope(kernel, kernel), request, Ct).GetAwaiter().GetResult();
            Assert.True(page.Rows.Count <= request.Limit);
            rows.AddRange(page.Rows.Cast<ContractListRow>());
            if (page.Next is null)
            {
                return rows;
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("contract.list did not end.");
    }

    private static string[] Codes(InMemoryKernel kernel, QueryRequest request) => [.. All(kernel, request).Select(r => r.Code)];

    [Fact]
    public void LV30_contracts_by_interval_start_date_customer_and_search()
    {
        // [SCENARIO] LV30: CT-1 (Acme OÜ, monthly from 1 Nov), CT-2 (Beta OÜ, quarterly from 1 Oct), CT-3 (Acme OÜ,
        // yearly from 1 Dec).
        var kernel = NewKernel(
            Ct1Contract(),
            Ct2Contract(),
            new CreateContract(Id(), Ct3, CustomerC, "Licences", Dec(1), BillingInterval.Yearly, BillingTiming.InAdvance, [Line("Licence", 10m, 1.11m)]));

        Assert.Equal([Ct1, Ct2, Ct3], Codes(kernel, Request(2)));
        Assert.Equal([Ct2], Codes(kernel, Request(2, filters: Filters(("interval", "quarterly")))));
        Assert.Equal([Ct1, Ct3], Codes(kernel, Request(2, start: (Nov(1), null))));
        Assert.Equal([Ct3, Ct1, Ct2], Codes(kernel, Request(2, sort: "-startDate")));
        Assert.Equal([Ct2], Codes(kernel, Request(2, q: "beta")));
        Assert.Equal([Ct3], Codes(kernel, Request(2, q: "licen")));
        Assert.Equal([Ct3], Codes(kernel, Request(2, filters: Filters(("customerId", CustomerC.ToString("D")), ("interval", "yearly")))));
        Assert.Equal([Ct1, Ct3, Ct2], Codes(kernel, Request(2, sort: "customerName")));
    }

    // ---- LV31: property ----------------------------------------------------------------------------------------------

    private sealed record NewContract(int Customer, int Day, int Interval, int Description);

    private static readonly Guid[] Customers = [CustomerC, CustomerD];
    private static readonly string[] Descriptions = ["Hosting and support", "Maintenance", "licences", "Õppeplatvorm"];
    private static readonly BillingInterval[] Intervals = [BillingInterval.Monthly, BillingInterval.Quarterly, BillingInterval.Yearly];

    private static InMemoryKernel Build(NewContract[] contracts)
    {
        var kernel = NewKernel();
        for (var i = 0; i < contracts.Length; i++)
        {
            var c = contracts[i];
            var command = new CreateContract(
                Id(),
                "K-" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                Customers[c.Customer],
                Descriptions[c.Description],
                new DateOnly(2026, 9, 1).AddDays(c.Day),
                Intervals[c.Interval],
                BillingTiming.InAdvance,
                [L1]);
            _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        }

        return kernel;
    }

    private static readonly string?[] Searches = [null, "k-1", "acme", "beta", "host", "õppe", "zz"];
    private static readonly string?[] Sorts = [null, "code", "-code", "customerName", "-customerName", "startDate", "-startDate"];
    private static readonly string?[] IntervalValues = [null, "monthly", "quarterly", "yearly"];

    [Fact]
    public void LV31_any_combination_on_the_contract_list_gives_exactly_the_matching_rows_in_order()
    {
        // [SCENARIO] LV31 for contract.list: ties by code (ordinal), descending the exact reverse.
        var contracts = Gen.Select(Gen.Int[0, 1], Gen.Int[0, 90], Gen.Int[0, 2], Gen.Int[0, 3], (c, d, i, s) => new NewContract(c, d, i, s)).Array[1, 14];
        var conditions = Gen.Select(Gen.Int[0, 6], Gen.Int[0, 6], Gen.Int[0, 2], Gen.Int[0, 3], Gen.Int[0, 90], Gen.Int[0, 90]);
        Gen.Select(contracts, conditions, Gen.Int[1, 4]).Sample((list, c, limit) =>
        {
            var (qi, si, ci, ii, from, to) = c;
            var q = Searches[qi];
            var sort = Sorts[si];
            var customer = ci < 2 ? Customers[ci].ToString("D") : null;
            var interval = IntervalValues[ii];
            DateOnly? startFrom = from == 0 ? null : new DateOnly(2026, 9, 1).AddDays(from);
            DateOnly? startTo = to == 0 ? null : new DateOnly(2026, 9, 1).AddDays(to);
            var kernel = Build(list);

            var all = All(kernel, Request(QueryDefinition.MaxLimit));
            Assert.Equal(all.Select(r => r.Code).Order(StringComparer.Ordinal), all.Select(r => r.Code));
            var kept = all.Where(r =>
                (q is null || ListKeys.SearchText(q).Length == 0 || new[] { r.Code, r.Description, r.CustomerName }.Any(f => ListKeys.Matches(new LookupOption(f, f), q)))
                && (customer is null || r.CustomerId == customer)
                && (interval is null || r.Interval == interval)
                && (startFrom is null || r.StartDate >= startFrom)
                && (startTo is null || r.StartDate <= startTo)).ToList();
            Comparison<ContractListRow> byCode = (a, b) => string.CompareOrdinal(a.Code, b.Code);
            Comparison<ContractListRow> byColumn = sort?.TrimStart('-') switch
            {
                "customerName" => (a, b) => string.CompareOrdinal(a.CustomerName.ToUpperInvariant(), b.CustomerName.ToUpperInvariant()),
                "startDate" => (a, b) => a.StartDate.CompareTo(b.StartDate),
                _ => (a, b) => 0,
            };
            var expected = kept.ToList();
            if (sort is not null)
            {
                expected.Sort((a, b) => byColumn(a, b) is var x && x != 0 ? x : byCode(a, b));
                if (sort.StartsWith('-'))
                {
                    expected.Reverse();
                }
            }

            var got = All(kernel, Request(limit, q, sort, Filters(("customerId", customer), ("interval", interval)), startFrom is null && startTo is null ? null : (startFrom, startTo)));

            Assert.Equal(expected.Select(r => r.Code), got.Select(r => r.Code));
        }, iter: 60);
    }
}
