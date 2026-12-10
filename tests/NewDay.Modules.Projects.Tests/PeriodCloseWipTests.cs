using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md §3 (PC30–PC35): a project whose WIP as of the period end
/// <c>project.post-wip</c> would still post is a hard close blocker (<c>project.wip-not-posted</c>). Givens: services
/// J54, WEB-1 with the month approved (WIP 1529.65 as of 30 Nov).
/// </summary>
public sealed class PeriodCloseWipTests
{
    private static ClosePeriod CloseNovember() => new(Id(), new DateOnly(2026, 11, 1));

    private static TypedError[] AssertBlocked(ScenarioResult result, params string[] projects)
    {
        result.ThenRefused(PeriodErrorCodes.CloseBlocked, "start");
        var errors = result.Executed.Errors;
        Assert.Equal(PeriodErrorCodes.CloseBlocked, errors[0].Code);
        Assert.Equal(("start", "wip-posted", "project.post-wip"), (errors[0].Field, errors[0].Rule, errors[0].Suggestion?.Command));
        Assert.Equal(projects.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), errors[0].Args!["count"]);
        Assert.Equal(string.Join(",", projects.Select(_ => ProjectErrors.WipNotPosted)), errors[0].Args!["blockers"]);
        var blockers = errors.Skip(1).ToArray();
        Assert.All(blockers, b => Assert.Equal((ProjectErrors.WipNotPosted, "start", "wip-posted", "project.post-wip"), (b.Code, b.Field, b.Rule, b.Suggestion?.Command)));
        Assert.Equal(
            projects.Select(p => Json(new Dictionary<string, string> { ["date"] = "2026-11-30", ["project"] = p })),
            blockers.Select(b => Json(b.Args)));
        return blockers;
    }

    private static void AssertClosed(ScenarioResult result)
    {
        var closed = Assert.Single(Events<PeriodClosed>(result.Executed));
        Assert.Equal((new DateOnly(2026, 11, 1), (IReadOnlyList<TypedError>?)null), (closed.Start, closed.Warnings));
    }

    [Fact]
    public void PC30_unposted_WIP_as_of_the_period_end_refuses_the_close()
    {
        // [SCENARIO] PC30
        AssertBlocked(WithMonthApproved().GivenExecuted(WipSetup()).When(CloseNovember()), Web1);
    }

    [Fact]
    public void PC31_after_posting_WIP_as_of_30_Nov_the_close_commits()
    {
        // [SCENARIO] PC31
        AssertClosed(WithMonthApproved().GivenExecuted([.. WipSetup(), Wip(Nov30)]).When(CloseNovember()));
    }

    [Fact]
    public void PC32_a_company_without_a_project_posting_setup_is_not_blocked()
    {
        // [SCENARIO] PC32
        AssertClosed(WithMonthApproved().When(CloseNovember()));
    }

    [Fact]
    public void PC33_a_moved_posting_setup_blocks_again_because_the_WIP_would_move()
    {
        // [SCENARIO] PC33 / J55a: same amount, other accounts: project.post-wip would post, so the close is blocked.
        var result = WithMonthApproved().GivenExecuted(
        [
            .. WipSetup(),
            Wip(Nov30),
            new CreateAccount(Id(), "1260", "Projektide lõpetamata tööd", AccountCategory.Asset),
            new CreateAccount(Id(), "3060", "Projektide lõpetamata tööde muutus", AccountCategory.Income),
            new SetProjectPostingSetup(Id(), "1260", "3060"),
        ]).When(CloseNovember());

        AssertBlocked(result, Web1);
    }

    [Fact]
    public void PC34_WIP_already_posted_as_of_a_later_date_cannot_be_posted_for_November_and_does_not_block()
    {
        // [SCENARIO] PC34: as of 31 Dec is after 30 Nov; project.post-wip as of 30 Nov would be refused
        // project.wip-as-of-before-last, so it cannot block.
        AssertClosed(WithMonthApproved().GivenExecuted([.. WipSetup(), Wip(Dec31, posting: Dec31)]).When(CloseNovember()));
    }

    [Fact]
    public void PC35_two_projects_give_two_blockers_ordered_by_project_code()
    {
        // [SCENARIO] PC35: FIX-1's F1 (5000.00, 30 Nov) is earned and unbilled (J58); WEB-1 as PC30.
        AssertBlocked(WithMonthApproved().GivenExecuted([.. WipSetup(), NewFix1()]).When(CloseNovember()), Fix1, Web1);
    }

    [Fact]
    public void PC35_posting_one_project_leaves_the_other_blocking()
    {
        // [SCENARIO] PC35: a blocker per project, not one for the company.
        AssertBlocked(WithMonthApproved().GivenExecuted([.. WipSetup(), NewFix1(), Wip(Nov30)]).When(CloseNovember()), Fix1);
    }
}
