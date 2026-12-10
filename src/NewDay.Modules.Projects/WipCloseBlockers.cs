using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// The projects module's close blocker (spec docs/specs/slice-4/period-close.md §3, PC30–PC35), reported through
/// <see cref="PeriodSlots.CloseBlockers"/>: a project whose <c>project.post-wip</c> as of the period end would post a
/// journal entry now (<see cref="ProjectErrors.WipNotPosted"/>, hard). Only when the company has a project posting
/// setup; a project whose WIP was already posted as of a later date cannot be posted as of the end, so it never blocks.
/// Pure; reads through the close's context (the company's project directory, ADR 0022, and each project).
/// </summary>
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
        foreach (var key in reads.Get<RecordKeys>(ProjectStreams.Directory(request.Company))?.Keys ?? [])
        {
            if (reads.Get<ProjectState>(StreamId.For(ProjectStreams.ProjectCategory, key)) is not { } project)
            {
                continue;
            }

            var ledger = ProjectRules.Ledger(project.ProjectCode, reads);
            if (WipHandlers.BeforeLast(ledger, end) is not null)
            {
                continue;
            }

            var (wip, posted, _, moved) = WipHandlers.Change(project, ledger, setup, end, reads);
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
}
