using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md PC37 (ADR 0022) on PostgreSQL: the projects provider reads the company's project
/// directory inside the close's read set, so a project created by another app server between the close's phases makes the
/// close rerun and see it.
/// </summary>
public sealed class PeriodCloseWipPostgresTests(ProjectsPostgres postgres) : IClassFixture<ProjectsPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Command[] Givens() =>
    [
        NewCompany(), ApplyPack(), NewCustomer(), NewCalendar(), NewR1(), NewR2(), NewWeb1(),
        .. RecordMonth(), ApproveMonth(), .. WipSetup(), Wip(Nov30),
    ];

    private static async Task RunAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
    }

    [Fact]
    public async Task PC37_a_project_created_between_the_phases_of_a_close_makes_it_rerun_and_refuse()
    {
        // [SCENARIO] PC37: WEB-1's WIP is posted, so the close is decided as clean; FIX-1 (F1 5000.00 earned on 30 Nov)
        // commits on another app server before the close's phase 2.
        var connectionString = await postgres.CreateDatabaseAsync();
        var close = new ClosePeriod(Id(), new DateOnly(2026, 11, 1));
        var attempts = new List<int>();
        await using var other = await PostgresKernel.CreateAsync(connectionString, AllModules(), cancellationToken: Ct);
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != close.CommandId)
                {
                    return;
                }

                attempts.Add(attempt);
                if (attempt == 0)
                {
                    await RunAsync(other, NewFix1());
                }
            },
        };
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, AllModules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        foreach (var command in Givens())
        {
            await RunAsync(other, command);
        }

        var preview = await other.SimulateAsync(TestContexts.Default, CommandPlan.Of(close with { CommandId = Id() }), Ct);
        Assert.True(preview.Succeeded, $"Without FIX-1 the close must be clean: {Json(preview.Errors)}");

        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(close), Ct);

        Assert.False(result.Committed, "The close was decided before FIX-1 existed and must not commit without seeing it.");
        // The first decision ran before FIX-1 existed (the hook created it between the phases); a refused rerun need not
        // pass through the hook again.
        Assert.Equal(0, attempts[0]);
        Assert.Equal(PeriodErrorCodes.CloseBlocked, result.Errors[0].Code);
        var blocker = Assert.Single(result.Errors.Skip(1));
        Assert.Equal((ProjectErrors.WipNotPosted, Fix1), (blocker.Code, blocker.Args!["project"]));
    }
}
