using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/list-usability-2.md section 2.3 (#364): projects, resources and time and expenses searched, sorted and
/// filtered; any combination on the time and expenses list gives exactly the matching rows (LV31).
/// </summary>
public sealed class ListUsabilityProjectTests
{
    private static QueryRequest Request(int limit, string? q = null, string? sort = null, IReadOnlyDictionary<string, string>? filters = null, (DateOnly? From, DateOnly? To)? date = null) =>
        new(filters ?? new Dictionary<string, string>(), null, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
            Ranges = date is { } d ? new Dictionary<string, QueryRange> { ["date"] = new(d.From, d.To) } : new Dictionary<string, QueryRange>(),
        };

    private static Dictionary<string, string> Filters(params (string Name, string? Value)[] filters) =>
        filters.Where(f => f.Value is not null).ToDictionary(f => f.Name, f => f.Value!, StringComparer.Ordinal);

    private static List<TRow> All<TRow>(InMemoryKernel kernel, string query, QueryRequest request)
    {
        var definition = Assert.Single(kernel.Catalog.Queries, x => x.Name == query);
        var rows = new List<TRow>();
        for (var guard = 0; guard < 10_000; guard++)
        {
            var page = definition.Read(PagedReadProbe.Scope(kernel, kernel), request, Ct).GetAwaiter().GetResult();
            Assert.True(page.Rows.Count <= request.Limit);
            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    private static bool Matches(string? q, params string?[] fields) =>
        q is null || ListKeys.SearchText(q).Length == 0 || fields.Any(f => f is not null && ListKeys.Matches(new LookupOption(f, f), q));

    private static string[] Codes(InMemoryKernel kernel, QueryRequest request) =>
        [.. All<ProjectListRow>(kernel, ProjectReadNames.ProjectList, request).Select(r => r.Code)];

    [Fact]
    public void LV27_projects_search_by_code_or_name_filter_by_billing_method_and_sort()
    {
        // [SCENARIO] LV27: WEB-1 "Acme web shop", FIX-1 "Acme support contract", MS-1 "Acme intranet".
        var kernel = NewKernel(NewWeb1(), NewFix1(), NewMs1());

        Assert.Equal(["FIX-1", "MS-1", "WEB-1"], Codes(kernel, Request(2)));
        Assert.Equal(["FIX-1"], Codes(kernel, Request(2, q: "support")));
        Assert.Equal(["WEB-1"], Codes(kernel, Request(2, q: "web")));
        Assert.Equal(["MS-1"], Codes(kernel, Request(2, filters: Filters(("billingMethod", "milestones")))));
        Assert.Equal(["WEB-1", "MS-1", "FIX-1"], Codes(kernel, Request(2, sort: "-code")));
        Assert.Equal(["MS-1", "FIX-1", "WEB-1"], Codes(kernel, Request(2, sort: "name")));
    }

    [Fact]
    public void LV28_resources_search_by_name_and_filter_by_blocked()
    {
        // [SCENARIO] LV28: Mari Maasikas, Jaan Tamm (blocked).
        var kernel = NewKernel(new UpdateResource(Id(), R2, Blocked: true));
        string[] Names(QueryRequest request) => [.. All<ResourceListRow>(kernel, ProjectReadNames.ResourceList, request).Select(r => r.Name)];

        Assert.Equal([R2Name, R1Name], Names(Request(2)));
        Assert.Equal([R2Name], Names(Request(2, q: "tamm")));
        Assert.Equal([R1Name], Names(Request(2, filters: Filters(("blocked", "false")))));
        Assert.Equal([R2Name], Names(Request(2, filters: Filters(("blocked", "true")))));
        Assert.Equal([R1Name, R2Name], Names(Request(2, sort: "-name")));
    }

    private static Guid[] Entries(InMemoryKernel kernel, QueryRequest request) =>
        [.. All<ProjectEntryListRow>(kernel, ProjectReadNames.EntryList, request).Select(r => Guid.Parse(r.Id))];

    [Fact]
    public void LV29_time_and_expenses_newest_first_by_kind_billable_status_date_and_search()
    {
        // [SCENARIO] LV29: E1 (2 Nov, Mari), X1 (2 Nov expense), E2 (3 Nov, Jaan), E3 (4 Nov, Jaan), E4 (5 Nov, PM not
        // billable); X1 and E2 approved. Ties on a date by id (E1 < X1).
        var kernel = NewKernel([NewWeb1(), .. RecordMonth(), Approve(X1, E2)]);

        Assert.Equal([E4, E3, E2, X1, E1], Entries(kernel, Request(2)));
        Assert.Equal([X1], Entries(kernel, Request(2, filters: Filters(("kind", "expense")))));
        Assert.Equal([E4], Entries(kernel, Request(2, filters: Filters(("billable", "false")))));
        Assert.Equal([E2, X1], Entries(kernel, Request(2, filters: Filters(("status", "approved")))));
        Assert.Equal([E3, E2], Entries(kernel, Request(2, date: (Nov3, Nov4))));
        Assert.Equal([E3, E2], Entries(kernel, Request(2, q: "checkout")));
        Assert.Equal([E3, E2], Entries(kernel, Request(2, q: "jaan")));
        Assert.Equal([E1, X1, E2, E3, E4], Entries(kernel, Request(2, sort: "date")));
    }

    // ---- LV31: property ----------------------------------------------------------------------------------------------

    /// <summary>One random step: record time or an expense on a project, approve or reject the n-th entry.</summary>
    private sealed record Step(int Kind, int Project, int Day, int Resource, int Description, bool Billable, int Target);

    private static readonly (string Project, string Task)[] Tasks = [(Web1, Analysis), (Web1, Dev), (Web1, Pm), (Fix1, Dev)];
    private static readonly string[] Descriptions = ["Requirements workshop", "Checkout page", "weekly status", "Taxi to client", "Õhtune hooldus"];

    private static InMemoryKernel Build(Step[] steps)
    {
        var kernel = NewKernel(NewWeb1(), NewFix1());
        var entries = new List<Guid>();
        foreach (var step in steps)
        {
            var (project, task) = Tasks[step.Project];
            var date = new DateOnly(2026, 11, step.Day);
            Command command;
            if (step.Kind <= 3 || entries.Count == 0)
            {
                var id = Guid.NewGuid();
                entries.Add(id);
                command = step.Kind == 3
                    ? new RecordProjectExpense(Id(), id, project, task, date, Descriptions[step.Description], 10m + step.Day, Billable: step.Billable, ResourceId: step.Resource == 0 ? R1 : R2)
                    : Time(id, step.Resource == 0 ? R1 : R2, task, date, 1m + step.Day % 4, Descriptions[step.Description], project, step.Billable);
            }
            else
            {
                var target = entries[step.Target % entries.Count];
                command = step.Kind == 4 ? Approve(target) : new RejectProjectEntry(Id(), target, "Wrong task");
            }

            _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        }

        return kernel;
    }

    private static readonly Gen<Step> Steps =
        Gen.Select(Gen.Int[0, 5], Gen.Int[0, 3], Gen.Int[1, 12], Gen.Int[0, 1], Gen.Int[0, 4], Gen.Bool, Gen.Int[0, 30], (k, p, d, r, s, b, t) => new Step(k, p, d, r, s, b, t));

    private static readonly string?[] Searches = [null, "web", "fix", "mari", "jaan", "checkout", "õhtune", "zz"];
    private static readonly string?[] Sorts = [null, "date", "-date", "projectCode", "-projectCode"];
    private static readonly string?[] Statuses = [null, "submitted", "approved", "rejected"];
    private static readonly string?[] Kinds = [null, "time", "expense"];
    private static readonly string?[] Billables = [null, "true", "false"];
    private static readonly string?[] Projects = [null, Web1, Fix1];

    [Fact]
    public void LV31_any_combination_on_time_and_expenses_gives_exactly_the_matching_rows_in_order()
    {
        // [SCENARIO] LV31: search (project, resource, description), sort, project, kind, billable, status and a date range.
        var conditions = Gen.Select(
            Gen.Select(Gen.Int[0, 7], Gen.Int[0, 4], Gen.Int[0, 3], Gen.Int[0, 2]),
            Gen.Select(Gen.Int[0, 2], Gen.Int[0, 2], Gen.Int[0, 12], Gen.Int[0, 12]));
        Gen.Select(Steps.Array[1, 16], conditions, Gen.Int[1, 4]).Sample((steps, c, limit) =>
        {
            var ((qi, si, sti, ki), (bi, pi, from, to)) = c;
            var q = Searches[qi];
            var sort = Sorts[si];
            var status = Statuses[sti];
            var kind = Kinds[ki];
            var billable = Billables[bi];
            var project = Projects[pi];
            DateOnly? dateFrom = from == 0 ? null : new DateOnly(2026, 11, from);
            DateOnly? dateTo = to == 0 ? null : new DateOnly(2026, 11, to);
            var kernel = Build(steps);

            var all = All<ProjectEntryListRow>(kernel, ProjectReadNames.EntryList, Request(QueryDefinition.MaxLimit));
            Comparison<ProjectEntryListRow> byId = (a, b) => string.CompareOrdinal(a.Id, b.Id);
            Comparison<ProjectEntryListRow> byDate = (a, b) => a.Date.CompareTo(b.Date) is var d && d != 0 ? d : byId(a, b);
            Comparison<ProjectEntryListRow> byProject = (a, b) => string.CompareOrdinal(a.ProjectCode, b.ProjectCode) is var p && p != 0 ? p : byId(a, b);
            static List<ProjectEntryListRow> Sorted(IEnumerable<ProjectEntryListRow> rows, Comparison<ProjectEntryListRow> by, bool descending)
            {
                var list = rows.ToList();
                list.Sort(by);
                if (descending)
                {
                    list.Reverse();
                }

                return list;
            }

            Assert.Equal(Sorted(all, byDate, descending: true).Select(r => r.Id), all.Select(r => r.Id));
            var kept = all.Where(r =>
                Matches(q, r.ProjectCode, r.ResourceName, r.Description)
                && (status is null || r.Status == status)
                && (kind is null || r.Kind == kind)
                && (billable is null || (r.Billable ? "true" : "false") == billable)
                && (project is null || r.ProjectCode == project)
                && (dateFrom is null || r.Date >= dateFrom)
                && (dateTo is null || r.Date <= dateTo)).ToList();
            var expected = sort is null ? kept : Sorted(kept, sort.TrimStart('-') == "date" ? byDate : byProject, sort.StartsWith('-'));

            var got = All<ProjectEntryListRow>(
                kernel,
                ProjectReadNames.EntryList,
                Request(limit, q, sort, Filters(("status", status), ("kind", kind), ("billable", billable), ("projectCode", project)), dateFrom is null && dateTo is null ? null : (dateFrom, dateTo)));

            Assert.Equal(expected.Select(r => r.Id), got.Select(r => r.Id));
        }, iter: 60);
    }
}
