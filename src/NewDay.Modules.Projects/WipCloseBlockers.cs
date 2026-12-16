using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// The projects module's close blocker (spec docs/specs/slice-4/period-close.md §3, PC30–PC35), reported through
/// <see cref="PeriodSlots.CloseBlockers"/>: a project whose <c>project.post-wip</c> as of the period end would post a
/// journal entry now (<see cref="ProjectErrors.WipNotPosted"/>, hard). Only when the company has a project posting
/// setup; a project whose WIP was already posted as of a later date cannot be posted as of the end, so it never blocks.
/// Pure; reads through the close's context.
/// </summary>
/// <remarks>
/// It reads only the projects that can still block at the end (decision 19, #318), found in the candidate rows
/// (<see cref="ProjectCloseRows"/>): (a) posted WIP not 0 and (b) unbilled entries (<c>projects.wip-open</c>), (c) an
/// invoice posted after the end (<c>projects.invoiced-month</c> of the months its bucket's index lists from the end's
/// month on), (d) a fixed-price or milestone plan line not invoiced now (<c>projects.billing-plans</c> against
/// <c>projects.plan-invoiced</c>). The per-project rule is unchanged, so the blockers equal the full scan's (PC81).
/// </remarks>
internal sealed class WipCloseBlockers : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        if (ProjectRules.AccountingCurrency(reads) is null
            || reads.Get<ProjectPostingSetupState>(ProjectStreams.Setup(request.Company)) is not { } setup)
        {
            return previous;
        }

        var blockers = new List<CloseBlocker>(previous);
        var end = request.End;
        foreach (var code in Candidates(request.Company, end, reads))
        {
            if (reads.Get<ProjectState>(ProjectStreams.Project(request.Company, code)) is not { } project)
            {
                continue;
            }

            var ledger = ProjectRules.Ledger(project.ProjectCode, reads);
            if (WipHandlers.BeforeLast(ledger, end) is not null)
            {
                continue;
            }

            var (wip, posted, _, moved) = WipHandlers.Change(project, ledger, setup, end, reads, readHeld: false);
            if (wip == posted && !moved)
            {
                continue;
            }

            var day = ProjectRules.Day(end);
            blockers.Add(new CloseBlocker(CloseBlockerSeverity.Hard, project.ProjectCode, new TypedError(
                ProjectErrors.WipNotPosted,
                $"The WIP of project {project.ProjectCode} as of {day} is not posted.",
                "start",
                "wip-posted",
                new SuggestedCommand(ProjectRules.Name<PostProjectWip>(), $"Post the project's WIP as of {day}."),
                ErrorArgs.Of(("date", day), ("project", project.ProjectCode)))));
        }

        return blockers;
    }

    /// <summary>The projects that can block at <paramref name="end"/> (decision 19's conditions a to d), each once, in ordinal order.</summary>
    private static SortedSet<string> Candidates(CompanyId company, DateOnly end, IReadContext reads)
    {
        var candidates = new SortedSet<string>(StringComparer.Ordinal);
        var from = ProjectCloseFolds.Month(end);
        for (var bucket = 0; bucket < ProjectCloseRows.Buckets; bucket++)
        {
            var key = ProjectCloseFolds.BucketKey(company, bucket);

            // (a) and (b): posted WIP or unbilled entries.
            candidates.UnionWith((reads.Get<ProjectWipOpenRow>(StreamId.For(ProjectCloseRows.WipOpenCategory, key))?.Projects ?? []).Select(p => p.ProjectCode));

            // (c): an invoice posted after the end, in the months the bucket's index lists from the end's month on (also
            // months no period covers, as postings outside the calendar are allowed while a company has none).
            foreach (var month in reads.Get<ProjectInvoicedMonthsRow>(StreamId.For(ProjectCloseRows.InvoicedMonthsCategory, key))?.Months ?? [])
            {
                if (string.CompareOrdinal(month, from) < 0)
                {
                    continue;
                }

                var invoiced = reads.Get<ProjectInvoicedMonthRow>(StreamId.For(ProjectCloseRows.InvoicedMonthCategory, ProjectCloseFolds.MonthKey(company, month, bucket)));
                candidates.UnionWith((invoiced?.Projects ?? []).Where(p => p.LatestPosting > end).Select(p => p.ProjectCode));
            }

            // (d): a fixed-price or milestone plan line not invoiced now. Both rows are read for every bucket, so the close's
            // fixed set of rows does not depend on which buckets hold plans.
            var plans = reads.Get<ProjectPlanLinesRow>(StreamId.For(ProjectCloseRows.BillingPlansCategory, key))?.Projects ?? [];
            var invoicedLines = (reads.Get<ProjectPlanLinesRow>(StreamId.For(ProjectCloseRows.PlanInvoicedCategory, key))?.Projects ?? [])
                .ToDictionary(p => p.ProjectCode, p => p.LineCodes.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
            candidates.UnionWith(plans
                .Where(p => p.LineCodes.Any(line => !(invoicedLines.TryGetValue(p.ProjectCode, out var done) && done.Contains(line))))
                .Select(p => p.ProjectCode));
        }

        return candidates;
    }
}
