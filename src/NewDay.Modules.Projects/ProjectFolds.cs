using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// The pure folds of the projects module: entry and ledger streams into their states, and the synchronous projections
/// (position, unbilled entries, task use, resource day, invoice link) the kernel writes in the commit transaction.
/// Replaying the event log through them rebuilds identical rows.
/// </summary>
internal static class ProjectFolds
{
    /// <summary>The events of an entry stream.</summary>
    internal static readonly Type[] EntryEvents =
    [
        typeof(ProjectTimeRecorded),
        typeof(ProjectExpenseRecorded),
        typeof(ProjectEntryApproved),
        typeof(ProjectEntryRejected),
        typeof(ProjectEntryReversed),
        typeof(ProjectEntryInvoiced),
        typeof(ProjectEntryInvoiceCredited),
    ];

    /// <summary>
    /// The entry events that can move an entry into or out of its project's unbilled row: approval (of a billable entry),
    /// reversal, invoicing and crediting. Recording and rejecting a submitted entry are not among them, so recording time
    /// changes no row that billing or WIP reads (spec services J72–J73).
    /// </summary>
    internal static readonly Type[] UnbilledEvents =
    [
        typeof(ProjectEntryApproved),
        typeof(ProjectEntryReversed),
        typeof(ProjectEntryInvoiced),
        typeof(ProjectEntryInvoiceCredited),
    ];

    /// <summary>The events that record an entry, and so put its task in use.</summary>
    internal static readonly Type[] RecordedEvents =
    [
        typeof(ProjectTimeRecorded),
        typeof(ProjectExpenseRecorded),
    ];

    /// <summary>The events of a project ledger stream that change the position.</summary>
    internal static readonly Type[] LedgerEvents =
    [
        typeof(ProjectMilestoneCompleted),
        typeof(ProjectInvoiced),
        typeof(ProjectInvoiceCredited),
        typeof(ProjectWipPosted),
    ];

    public static ProjectEntryState? ApplyEntry(ProjectEntryState? state, Event e) => e switch
    {
        ProjectTimeRecorded t => new ProjectEntryState(
            t.EntryId, ProjectEntryKind.Time, t.ProjectCode, t.TaskCode, t.ResourceId, t.ResourceName, t.Date, t.Hours, t.Description, t.Billable,
            t.UnitCost, t.UnitPrice, t.Cost, t.Value, ProjectEntryStatus.Submitted, null, null),
        ProjectExpenseRecorded x => new ProjectEntryState(
            x.EntryId, ProjectEntryKind.Expense, x.ProjectCode, x.TaskCode, x.ResourceId, null, x.Date, 1m, x.Description, x.Billable,
            x.Cost, x.Value, x.Cost, x.Value, ProjectEntryStatus.Submitted, null, null),
        ProjectEntryApproved when state is not null => state with { Status = ProjectEntryStatus.Approved },
        ProjectEntryRejected when state is not null => state with { Status = ProjectEntryStatus.Rejected },
        ProjectEntryReversed when state is not null => state with { Status = ProjectEntryStatus.Reversed },
        ProjectEntryInvoiced i when state is not null => state with { InvoiceNo = i.InvoiceNo, InvoicedOn = i.PostingDate },
        ProjectEntryInvoiceCredited when state is not null => state with { InvoiceNo = null, InvoicedOn = null },
        _ => state,
    };

    public static ProjectLedgerState? ApplyLedger(ProjectLedgerState? state, Event e)
    {
        switch (e)
        {
            case ProjectMilestoneCompleted m:
            {
                var ledger = state ?? Empty(m.ProjectCode);
                return ledger with { PlanLines = Upsert(ledger.PlanLines, m.LineCode, p => p with { CompletedOn = m.CompletionDate }) };
            }

            case ProjectInvoiced i:
            {
                var ledger = state ?? Empty(i.ProjectCode);
                var lines = ledger.PlanLines;
                foreach (var code in i.PlanLineCodes)
                {
                    lines = Upsert(lines, code, p => p with { InvoiceNo = i.InvoiceNo, InvoicedOn = i.PostingDate });
                }

                return ledger with { PlanLines = lines, Invoices = [.. ledger.Invoices, new ProjectInvoiceRef(i.InvoiceNo, i.PostingDate, i.Net, null)] };
            }

            case ProjectInvoiceCredited c:
            {
                var ledger = state ?? Empty(c.ProjectCode);
                var lines = ledger.PlanLines;
                foreach (var code in c.PlanLineCodes)
                {
                    lines = Upsert(lines, code, p => p with { InvoiceNo = null, InvoicedOn = null });
                }

                return ledger with
                {
                    PlanLines = lines,
                    Invoices = [.. ledger.Invoices.Select(r => r.InvoiceNo == c.InvoiceNo ? r with { CreditMemoNo = c.CreditMemoNo } : r)],
                    Credits = [.. ledger.Credits, new ProjectInvoiceCredit(c.InvoiceNo, c.CreditMemoNo, c.PostingDate)],
                };
            }

            case ProjectWipPosted w:
                return (state ?? Empty(w.ProjectCode)) with { PostedWip = w.Wip, WipAsOf = w.AsOf };

            default:
                return state;
        }
    }

    public static ProjectBillingState? ApplyBilling(ProjectBillingState? state, Event e) =>
        e is ProjectBillingRequested r ? new ProjectBillingState(r) : state;

    /// <summary>The project an entry or ledger event belongs to, or null.</summary>
    public static string? ProjectOf(Event e) => e switch
    {
        ProjectTimeRecorded t => t.ProjectCode,
        ProjectExpenseRecorded x => x.ProjectCode,
        ProjectEntryApproved a => a.ProjectCode,
        ProjectEntryRejected r => r.ProjectCode,
        ProjectEntryReversed r => r.ProjectCode,
        ProjectEntryInvoiced i => i.ProjectCode,
        ProjectEntryInvoiceCredited c => c.ProjectCode,
        ProjectMilestoneCompleted m => m.ProjectCode,
        ProjectInvoiced i => i.ProjectCode,
        ProjectInvoiceCredited c => c.ProjectCode,
        ProjectWipPosted w => w.ProjectCode,
        _ => null,
    };

    /// <summary>The row key of a per-project projection: the company of the stream and the event's project.</summary>
    public static string? ProjectKey(StreamId stream, Event e) =>
        ProjectOf(e) is { } project ? ProjectStreams.CompanyPart(stream) + ":" + project : null;

    /// <summary>
    /// The position: an entry event changes it by what the entry contributes after the event minus what it contributed
    /// before; ledger events add invoiced net, take credited net off and set the posted WIP.
    /// </summary>
    public static ProjectPosition? ApplyPosition(ProjectPosition? position, SyncFoldInput input)
    {
        var e = input.Event;
        if (ProjectOf(e) is not { } project)
        {
            return position;
        }

        var p = position ?? new ProjectPosition(project, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
        switch (e)
        {
            case ProjectInvoiced i:
                return p with { InvoicedNet = p.InvoicedNet + i.Net };
            case ProjectInvoiceCredited c:
                return p with { InvoicedNet = p.InvoicedNet - c.Net };
            case ProjectWipPosted w:
                return p with { PostedWip = w.Wip };
            case ProjectMilestoneCompleted:
                return p;
        }

        var before = Contribution(input.Before as ProjectEntryState);
        var after = Contribution(input.After as ProjectEntryState);
        return p with
        {
            SubmittedHours = p.SubmittedHours + after.Submitted - before.Submitted,
            ApprovedHours = p.ApprovedHours + after.Approved - before.Approved,
            ActualCost = p.ActualCost + after.Cost - before.Cost,
            UnbilledHours = p.UnbilledHours + after.UnbilledHours - before.UnbilledHours,
            UnbilledValue = p.UnbilledValue + after.UnbilledValue - before.UnbilledValue,
        };
    }

    /// <summary>
    /// The unbilled row: the entry after the event is in it when it is approved, billable and uninvoiced (its summary
    /// replaces the earlier one in place, or goes last), and out of it otherwise.
    /// </summary>
    public static ProjectUnbilledEntries? ApplyUnbilled(ProjectUnbilledEntries? row, SyncFoldInput input)
    {
        if (input.After is not ProjectEntryState entry)
        {
            return row;
        }

        var current = row ?? new ProjectUnbilledEntries(entry.ProjectCode, []);
        if (!IsUnbilled(entry))
        {
            return current with { Entries = [.. current.Entries.Where(s => s.EntryId != entry.EntryId)] };
        }

        var summary = new ProjectEntrySummary(entry.EntryId, entry.Kind, entry.TaskCode, entry.Date, entry.Billable, entry.Quantity, entry.Cost, entry.Value);
        return current with
        {
            Entries = current.Entries.Any(s => s.EntryId == entry.EntryId)
                ? [.. current.Entries.Select(s => s.EntryId == entry.EntryId ? summary : s)]
                : [.. current.Entries, summary],
        };
    }

    /// <summary>True when the entry is unbilled work: approved, billable and not on an uncredited invoice.</summary>
    public static bool IsUnbilled(ProjectEntryState entry) =>
        entry.Status == ProjectEntryStatus.Approved && entry.Billable && entry.InvoiceNo is null;

    /// <summary>The row key of a task's use: the company of the stream, the entry's project and task.</summary>
    public static string? TaskUseKey(StreamId stream, Event e) => e switch
    {
        ProjectTimeRecorded t => ProjectStreams.TaskUseKey(ProjectStreams.CompanyPart(stream), t.ProjectCode, t.TaskCode),
        ProjectExpenseRecorded x => ProjectStreams.TaskUseKey(ProjectStreams.CompanyPart(stream), x.ProjectCode, x.TaskCode),
        _ => null,
    };

    /// <summary>A task's use: one more entry recorded on it (rejected and reversed entries keep counting).</summary>
    public static ProjectTaskUse? ApplyTaskUse(ProjectTaskUse? use, SyncFoldInput input) => input.Event switch
    {
        ProjectTimeRecorded t => new ProjectTaskUse(t.ProjectCode, t.TaskCode, (use?.Entries ?? 0) + 1),
        ProjectExpenseRecorded x => new ProjectTaskUse(x.ProjectCode, x.TaskCode, (use?.Entries ?? 0) + 1),
        _ => use,
    };

    public static ResourceDayState? ApplyResourceDay(ResourceDayState? day, ProjectTimeRecorded e) =>
        day is null ? new ResourceDayState(e.ResourceId, e.Date, [e.EntryId]) : day with { EntryIds = [.. day.EntryIds, e.EntryId] };

    public static ProjectInvoiceLink? ApplyInvoiceLink(ProjectInvoiceLink? link, ProjectInvoiced e) =>
        new(e.InvoiceNo, e.ProjectCode, e.PostingDate, e.Net, e.EntryIds, e.PlanLineCodes);

    /// <summary>What an entry in its state adds to the position.</summary>
    private static (decimal Submitted, decimal Approved, decimal Cost, decimal UnbilledHours, decimal UnbilledValue) Contribution(ProjectEntryState? entry)
    {
        if (entry is null)
        {
            return default;
        }

        var hours = entry.Kind == ProjectEntryKind.Time ? entry.Quantity : 0m;
        return entry.Status switch
        {
            ProjectEntryStatus.Submitted => (hours, 0m, 0m, 0m, 0m),
            ProjectEntryStatus.Approved when entry.Billable && entry.InvoiceNo is null => (0m, hours, entry.Cost, hours, entry.Value),
            ProjectEntryStatus.Approved => (0m, hours, entry.Cost, 0m, 0m),
            _ => default,
        };
    }

    private static ProjectLedgerState Empty(string project) => new(project, [], [], 0m, null, []);

    private static IReadOnlyList<PlanLineProgress> Upsert(IReadOnlyList<PlanLineProgress> lines, string code, Func<PlanLineProgress, PlanLineProgress> change) =>
        lines.Any(l => l.Code == code)
            ? [.. lines.Select(l => l.Code == code ? change(l) : l)]
            : [.. lines, change(new PlanLineProgress(code, null, null, null))];
}
