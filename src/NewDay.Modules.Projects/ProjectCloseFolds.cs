using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// The pure folds and keys of the period close's candidate rows (<see cref="ProjectCloseRows"/>, docs/specs/slice-4/
/// period-close.md decision 19, #318). No reads and no clock. A key function returns no key for an event that changes
/// neither a row's membership nor anything it stores, so such an event writes no row and takes no lock on one; the
/// month index (<see cref="ProjectCloseRows.InvoicedMonthsCategory"/>) is keyed on a project's first invoice in a month
/// and then always rewritten. Replaying the log through them rebuilds identical rows.
/// </summary>
internal static class ProjectCloseFolds
{
    /// <summary>The entry events that can move an entry into or out of its project's unbilled row, and the WIP posting.</summary>
    internal static readonly Type[] WipOpenEvents = [.. ProjectFolds.UnbilledEvents, typeof(ProjectWipPosted)];

    /// <summary>The ledger events that change which plan lines are invoiced.</summary>
    internal static readonly Type[] PlanInvoicedEvents = [typeof(ProjectInvoiced), typeof(ProjectInvoiceCredited)];

    /// <summary>The project invoice event (the months rows).</summary>
    internal static readonly Type[] InvoicedEvents = [typeof(ProjectInvoiced)];

    /// <summary>
    /// The bucket of a project code: the unsigned 64-bit FNV-1a hash of its UTF-16 code units (offset basis
    /// 14695981039346656037, prime 1099511628211, as the kernel's lock keys) modulo 16, as two digits. Stable across
    /// processes and versions; changing it is a refold.
    /// </summary>
    /// <param name="projectCode">The project code.</param>
    public static string Bucket(string projectCode)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in projectCode)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        return ((int)(hash % ProjectCloseRows.Buckets)).ToString("D2", CultureInfo.InvariantCulture);
    }

    /// <summary>The key of the bucket <paramref name="bucket"/> of a company's row.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bucket">The bucket, 0 to 15.</param>
    public static string BucketKey(CompanyId company, int bucket) =>
        company.Value.ToString("D") + ":" + bucket.ToString("D2", CultureInfo.InvariantCulture);

    /// <summary>The key of the bucket <paramref name="bucket"/> of a company's invoiced-month row of <paramref name="month"/>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="month">The month, <c>yyyy-MM</c>.</param>
    /// <param name="bucket">The bucket, 0 to 15.</param>
    public static string MonthKey(CompanyId company, string month, int bucket) =>
        company.Value.ToString("D") + ":" + month + ":" + bucket.ToString("D2", CultureInfo.InvariantCulture);

    /// <summary>A month as the rows write it: <c>yyyy-MM</c>.</summary>
    /// <param name="date">A date of the month.</param>
    public static string Month(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static string Key(StreamId stream, string projectCode) => ProjectStreams.CompanyPart(stream) + ":" + Bucket(projectCode);

    // ---- projects.wip-open ---------------------------------------------------------------------------------------------

    /// <summary>What an entry or WIP event changes in its project's wip-open entry: the unbilled count's change, the posted flag (null: unchanged).</summary>
    private static (string Project, int Count, bool? Posted)? WipOpenChange(SyncFoldInput input)
    {
        switch (input.Event)
        {
            case ProjectWipPosted w:
            {
                var before = input.Before is ProjectLedgerState { PostedWip: not 0m };
                var after = input.After is ProjectLedgerState { PostedWip: not 0m };
                return before == after ? null : (w.ProjectCode, 0, after);
            }

            default:
            {
                if (input.After is not ProjectEntryState entry)
                {
                    return null;
                }

                var delta = (ProjectFolds.IsUnbilled(entry) ? 1 : 0) - (input.Before is ProjectEntryState was && ProjectFolds.IsUnbilled(was) ? 1 : 0);
                return delta == 0 ? null : (entry.ProjectCode, delta, null);
            }
        }
    }

    /// <summary>The wip-open row an event changes: its project's bucket, or none when neither the count nor the flag changes.</summary>
    public static IReadOnlyList<string> WipOpenKeys(SyncFoldInput input) =>
        WipOpenChange(input) is { } change ? [Key(input.Stream, change.Project)] : [];

    /// <summary>
    /// A wip-open row: the project's unbilled count moves by the entry's change (<c>IsUnbilled(After) − IsUnbilled(Before)</c>)
    /// and its flag follows a WIP posting; a project leaves the row when both are clear.
    /// </summary>
    public static ProjectWipOpenRow? FoldWipOpen(string key, ProjectWipOpenRow? row, SyncFoldInput input)
    {
        if (WipOpenChange(input) is not { } change)
        {
            return row;
        }

        var projects = (row?.Projects ?? []).ToDictionary(p => p.ProjectCode, StringComparer.Ordinal);
        var current = projects.GetValueOrDefault(change.Project) ?? new ProjectWipOpen(change.Project, 0, false);
        var next = new ProjectWipOpen(change.Project, current.UnbilledEntries + change.Count, change.Posted ?? current.WipPosted);
        if (next.UnbilledEntries == 0 && !next.WipPosted)
        {
            projects.Remove(change.Project);
        }
        else
        {
            projects[change.Project] = next;
        }

        return new ProjectWipOpenRow([.. projects.Values.OrderBy(p => p.ProjectCode, StringComparer.Ordinal)]);
    }

    // ---- projects.invoiced-month and projects.invoiced-months ----------------------------------------------------------

    /// <summary>The latest posting date of the project's invoices in the invoice's month before it; null when it is the first.</summary>
    private static DateOnly? LatestBefore(SyncFoldInput input, ProjectInvoiced invoice)
    {
        var month = Month(invoice.PostingDate);
        var dates = ((input.Before as ProjectLedgerState)?.Invoices ?? [])
            .Where(i => Month(i.PostingDate) == month)
            .Select(i => (DateOnly?)i.PostingDate)
            .ToArray();
        return dates.Length == 0 ? null : dates.Max();
    }

    /// <summary>The invoiced-month row an invoice changes: none when an earlier invoice of the project in that month is not older.</summary>
    public static IReadOnlyList<string> InvoicedMonthKeys(SyncFoldInput input) =>
        input.Event is ProjectInvoiced invoice && !(LatestBefore(input, invoice) >= invoice.PostingDate)
            ? [ProjectStreams.CompanyPart(input.Stream) + ":" + Month(invoice.PostingDate) + ":" + Bucket(invoice.ProjectCode)]
            : [];

    /// <summary>An invoiced-month row: the project with the latest posting date of its invoices in the month. Never shrinks.</summary>
    public static ProjectInvoicedMonthRow? FoldInvoicedMonth(string key, ProjectInvoicedMonthRow? row, SyncFoldInput input)
    {
        if (input.Event is not ProjectInvoiced invoice)
        {
            return row;
        }

        var projects = (row?.Projects ?? []).ToDictionary(p => p.ProjectCode, StringComparer.Ordinal);
        var latest = projects.TryGetValue(invoice.ProjectCode, out var listed) && listed.LatestPosting > invoice.PostingDate ? listed.LatestPosting : invoice.PostingDate;
        projects[invoice.ProjectCode] = new ProjectInvoicedInMonth(invoice.ProjectCode, latest);
        return new ProjectInvoicedMonthRow([.. projects.Values.OrderBy(p => p.ProjectCode, StringComparer.Ordinal)]);
    }

    /// <summary>The months row an invoice changes: its bucket's, on the project's first invoice in that month.</summary>
    public static IReadOnlyList<string> InvoicedMonthsKeys(SyncFoldInput input) =>
        input.Event is ProjectInvoiced invoice && LatestBefore(input, invoice) is null ? [Key(input.Stream, invoice.ProjectCode)] : [];

    /// <summary>A months row: the months with an invoiced-month row of the bucket, in ordinal order. Never shrinks; always rewritten when keyed.</summary>
    public static ProjectInvoicedMonthsRow? FoldInvoicedMonths(string key, ProjectInvoicedMonthsRow? row, SyncFoldInput input)
    {
        if (input.Event is not ProjectInvoiced invoice)
        {
            return row;
        }

        var months = new SortedSet<string>(row?.Months ?? [], StringComparer.Ordinal) { Month(invoice.PostingDate) };
        return new ProjectInvoicedMonthsRow([.. months]);
    }

    // ---- projects.plan-invoiced ----------------------------------------------------------------------------------------

    /// <summary>The plan line codes a ledger state shows as invoiced now, in ordinal order.</summary>
    private static string[] Invoiced(object? ledger) =>
        [.. ((ledger as ProjectLedgerState)?.PlanLines ?? []).Where(l => l.InvoiceNo is not null).Select(l => l.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static string? LedgerProject(SyncFoldInput input) => input.Event switch
    {
        ProjectInvoiced i => i.ProjectCode,
        ProjectInvoiceCredited c => c.ProjectCode,
        _ => null,
    };

    /// <summary>The plan-invoiced row a ledger event changes: none when the invoiced plan lines stay the same.</summary>
    public static IReadOnlyList<string> PlanInvoicedKeys(SyncFoldInput input) =>
        LedgerProject(input) is { } project && !Invoiced(input.Before).SequenceEqual(Invoiced(input.After), StringComparer.Ordinal)
            ? [Key(input.Stream, project)]
            : [];

    /// <summary>A plan-invoiced row: the project's invoiced plan line codes after the event; it leaves the row when none is.</summary>
    public static ProjectPlanLinesRow? FoldPlanInvoiced(string key, ProjectPlanLinesRow? row, SyncFoldInput input) =>
        LedgerProject(input) is { } project ? WithLines(row, project, Invoiced(input.After)) : row;

    // ---- projects.billing-plans (a record projection, ADR 0023) ---------------------------------------------------------

    /// <summary>The plan line codes of a fixed-price or milestone project in this version, in ordinal order; none for time and materials.</summary>
    private static string[] PlanCodes(ProjectState? project) =>
        project is null || project.BillingMethod == BillingMethod.TimeAndMaterials
            ? []
            : [.. project.BillingPlan.Select(l => l.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>The billing-plans row a project save changes: none when its plan line codes stay the same.</summary>
    public static IReadOnlyList<string> BillingPlanKeys(StreamId record, ProjectState? before, ProjectState after) =>
        PlanCodes(before).SequenceEqual(PlanCodes(after), StringComparer.Ordinal)
            ? []
            : [ProjectStreams.CompanyPart(record) + ":" + Bucket(after.ProjectCode)];

    /// <summary>A billing-plans row: the project's plan line codes in its current version; it leaves the row when it has none.</summary>
    public static ProjectPlanLinesRow? FoldBillingPlans(string key, ProjectPlanLinesRow? row, StreamId record, ProjectState? before, ProjectState after) =>
        WithLines(row, after.ProjectCode, PlanCodes(after));

    private static ProjectPlanLinesRow WithLines(ProjectPlanLinesRow? row, string project, string[] codes)
    {
        var projects = (row?.Projects ?? []).Where(p => p.ProjectCode != project).ToList();
        if (codes.Length > 0)
        {
            projects.Add(new ProjectPlanLines(project, codes));
        }

        return new ProjectPlanLinesRow([.. projects.OrderBy(p => p.ProjectCode, StringComparer.Ordinal)]);
    }
}
