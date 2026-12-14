using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Shared kit of docs/specs/slice-4/period-close.md §7 (#318, decision 19): projects of the three billing methods by
/// code, the candidate rows read independently of the module (own bucket hash, own keys), and the full-scan oracle.
/// </summary>
internal static class PeriodCloseCandidates
{
    public static readonly DateOnly Sep30 = new(2026, 9, 30);
    public static readonly DateOnly Oct1 = new(2026, 10, 1);
    public static readonly DateOnly Oct2 = new(2026, 10, 2);
    public static readonly DateOnly Oct5 = new(2026, 10, 5);
    public static readonly DateOnly Oct10 = new(2026, 10, 10);
    public static readonly DateOnly Oct15 = new(2026, 10, 15);
    public static readonly DateOnly Oct20 = new(2026, 10, 20);
    public static readonly DateOnly Oct31 = new(2026, 10, 31);
    public static readonly DateOnly Nov1 = new(2026, 11, 1);
    public static readonly DateOnly Dec1 = new(2026, 12, 1);
    public static readonly DateOnly Dec3 = new(2026, 12, 3);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A time-and-materials project for C with task DEV.</summary>
    public static CreateProject Tm(string code) =>
        new(Id(), code, "Project " + code, CustomerC, BillingMethod.TimeAndMaterials, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new ProjectTask(Dev, "Development")]);

    /// <summary>A fixed-price project for C with the given plan lines.</summary>
    public static CreateProject Fixed(string code, params ProjectBillingPlanLine[] lines) =>
        new(Id(), code, "Project " + code, CustomerC, BillingMethod.FixedPrice, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new ProjectTask(Dev, "Development")], BillingPlan: lines);

    /// <summary>A milestone project for C with the given plan lines.</summary>
    public static CreateProject Milestones(string code, params ProjectBillingPlanLine[] lines) =>
        new(Id(), code, "Project " + code, CustomerC, BillingMethod.Milestones, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new ProjectTask(Dev, "Development")], BillingPlan: lines);

    /// <summary>One hour of R1 on the project on <paramref name="date"/>, recorded and approved.</summary>
    public static Command[] ApprovedTime(string project, DateOnly date, decimal hours = 1m)
    {
        var entry = Id();
        return [Time(entry, R1, Dev, date, hours, "Work", project: project), Approve(entry)];
    }

    // ---- the rows, read independently of the module --------------------------------------------------------------------

    /// <summary>Decision 19's bucket: the unsigned 64-bit FNV-1a hash of the code's UTF-16 code units, modulo 16.</summary>
    public static int Bucket(string code)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in code)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        return (int)(hash % 16UL);
    }

    private static string CompanyKey => Company.Value.ToString("D");

    private static string B(int bucket) => bucket.ToString("D2", Inv);

    public static string Month(DateOnly date) => date.ToString("yyyy-MM", Inv);

    public static StreamId WipOpenRow(int bucket) => StreamId.For(ProjectCloseRows.WipOpenCategory, CompanyKey + ":" + B(bucket));

    public static StreamId InvoicedMonthRow(string month, int bucket) => StreamId.For(ProjectCloseRows.InvoicedMonthCategory, CompanyKey + ":" + month + ":" + B(bucket));

    public static StreamId InvoicedMonthsRow(int bucket) => StreamId.For(ProjectCloseRows.InvoicedMonthsCategory, CompanyKey + ":" + B(bucket));

    public static StreamId BillingPlansRow(int bucket) => StreamId.For(ProjectCloseRows.BillingPlansCategory, CompanyKey + ":" + B(bucket));

    public static StreamId PlanInvoicedRow(int bucket) => StreamId.For(ProjectCloseRows.PlanInvoicedCategory, CompanyKey + ":" + B(bucket));

    /// <summary>The categories of decision 19's rows.</summary>
    public static readonly string[] Categories =
    [
        ProjectCloseRows.WipOpenCategory, ProjectCloseRows.InvoicedMonthCategory, ProjectCloseRows.InvoicedMonthsCategory,
        ProjectCloseRows.BillingPlansCategory, ProjectCloseRows.PlanInvoicedCategory,
    ];

    /// <summary>Every wip-open entry with the bucket of the row it is in.</summary>
    public static (int Bucket, ProjectWipOpen Entry)[] WipOpen(InMemoryKernel kernel) =>
        [.. Enumerable.Range(0, 16).SelectMany(b => (kernel.State<ProjectWipOpenRow>(WipOpenRow(b))?.Projects ?? []).Select(p => (b, p)))];

    public static (int Bucket, ProjectPlanLines Entry)[] PlanLines(InMemoryKernel kernel, Func<int, StreamId> row) =>
        [.. Enumerable.Range(0, 16).SelectMany(b => (kernel.State<ProjectPlanLinesRow>(row(b))?.Projects ?? []).Select(p => (b, p)))];

    public static IReadOnlyList<ProjectInvoicedInMonth> InvoicedIn(InMemoryKernel kernel, string month, int bucket) =>
        kernel.State<ProjectInvoicedMonthRow>(InvoicedMonthRow(month, bucket))?.Projects ?? [];

    public static IReadOnlyList<string> MonthsOf(InMemoryKernel kernel, int bucket) =>
        kernel.State<ProjectInvoicedMonthsRow>(InvoicedMonthsRow(bucket))?.Months ?? [];

    /// <summary>Every state of decision 19's categories as JSON, keyed by stream (to look for names and amounts).</summary>
    public static string RowsJson(InMemoryKernel kernel) => Json(kernel.Streams()
        .Where(s => Categories.Contains(s.Key.Category))
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Key = s.Key.ToString(), s.Value.Version, s.Value.State }));

    // ---- the full scan (the #70 provider) as the oracle ----------------------------------------------------------------

    /// <summary>
    /// The projects the #70 provider blocks for at <paramref name="end"/>, in ordinal order: with a project posting setup,
    /// every project whose <c>project.post-wip</c> as of the end would post (period-close decision 7, "WIP blocks exactly
    /// when project.post-wip as of the period end would post"): a simulation that posts a journal entry, or is refused for
    /// anything but <c>project.wip-as-of-before-last</c> (which cannot be posted, so cannot block).
    /// </summary>
    public static string[] FullScan(InMemoryKernel kernel, IEnumerable<string> projects, DateOnly end)
    {
        if (kernel.State<ProjectPostingSetupState>(ProjectStreams.Setup(Company)) is null)
        {
            return [];
        }

        var blocking = new List<string>();
        foreach (var code in projects.Where(p => kernel.State<ProjectState>(ProjectStreams.Project(Company, p)) is not null).Order(StringComparer.Ordinal))
        {
            var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Wip(end, project: code)));
            if (simulated.Errors.Any(e => e.Code == ProjectErrors.WipAsOfBeforeLast))
            {
                continue;
            }

            if (!simulated.Succeeded || simulated.JournalEntries.Count > 0)
            {
                blocking.Add(code);
            }
        }

        return [.. blocking];
    }

    /// <summary>The blocker the #70 provider raises for a project at <paramref name="end"/>, without its message (module text).</summary>
    public static object ExpectedBlocker(string project, DateOnly end) => new
    {
        Subject = project,
        Code = ProjectErrors.WipNotPosted,
        Field = "start",
        Rule = "wip-posted",
        Suggestion = "project.post-wip",
        Args = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["date"] = end.ToString("yyyy-MM-dd", Inv), ["project"] = project },
    };

    public static object Shape(CloseBlocker blocker) => new
    {
        blocker.Subject,
        blocker.Error.Code,
        blocker.Error.Field,
        blocker.Error.Rule,
        Suggestion = blocker.Error.Suggestion?.Command,
        Args = new SortedDictionary<string, string>(blocker.Error.Args?.ToDictionary() ?? [], StringComparer.Ordinal),
    };

    /// <summary>The projects module's blockers asked directly from the slot, with the request's dates.</summary>
    public static CloseBlocker[] Blockers(InMemoryKernel kernel, DateOnly start, DateOnly end) =>
    [
        .. kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(Company, start, end)), Ct)
            .GetAwaiter().GetResult()
            .Where(b => b.Error.Code == ProjectErrors.WipNotPosted),
    ];

    /// <summary>Fails unless the close was refused for exactly these projects' WIP (count, codes, order, args).</summary>
    public static void AssertBlocked(ExecutionResult result, DateOnly end, params string[] projects)
    {
        Assert.False(result.Committed || result.Succeeded, $"The close must be refused for {string.Join(",", projects)}.");
        var errors = result.Errors;
        Assert.Equal(PeriodErrorCodes.CloseBlocked, errors[0].Code);
        Assert.Equal(projects.Length.ToString(Inv), errors[0].Args!["count"]);
        Assert.Equal(string.Join(",", projects.Select(_ => ProjectErrors.WipNotPosted)), errors[0].Args!["blockers"]);
        var blockers = errors.Skip(1).ToArray();
        Assert.All(blockers, b => Assert.Equal((ProjectErrors.WipNotPosted, "start", "wip-posted", "project.post-wip"), (b.Code, b.Field, b.Rule, b.Suggestion?.Command)));
        Assert.Equal(
            projects.Select(p => Json(new Dictionary<string, string> { ["date"] = end.ToString("yyyy-MM-dd", Inv), ["project"] = p })),
            blockers.Select(b => Json(b.Args)));
    }

    /// <summary>Fails unless the close committed (or, simulated, succeeded) with no warnings.</summary>
    public static void AssertClosed(ExecutionResult result, DateOnly start)
    {
        Assert.True(result.Succeeded, $"The close must succeed, but got {Json(result.Errors)}");
        var closed = Assert.Single(Events<PeriodClosed>(result));
        Assert.Equal((start, (IReadOnlyList<TypedError>?)null), (closed.Start, closed.Warnings));
    }
}
