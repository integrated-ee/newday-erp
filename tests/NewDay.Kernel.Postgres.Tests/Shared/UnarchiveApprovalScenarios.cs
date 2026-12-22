using CsCheck;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md erratum #885, CA65–CA70: while a company is archived, a waiting request of exactly
/// <c>company.unarchive</c> can be approved or rejected, and no other. On both kernels; every answer is simulated and executed.
/// The approver's rights (CA71) are the gateway's, in Contracts.Tests.
/// </summary>
public abstract class UnarchiveApprovalScenarios(IKernelFactory factory, PolicyClock clock, PropertyBudget budget)
{
    /// <summary>The company of the tests; persons need approval to unarchive it and to write a memo.</summary>
    private async Task<IKernelUnderTest> StartAsync()
    {
        clock.Now = At;
        var kernel = await factory.StartAsync(new PayTestModule(), new MemoTestModule(), new CompanyArchiveModule());
        await kernel.SetPolicyAsync(
            Rule("unarchive", ActorKind.Person, "company.unarchive", AutonomyLevel.ApprovalRequired),
            Rule("memo", ActorKind.Person, "memo-test.write", AutonomyLevel.ApprovalRequired));
        return kernel;
    }

    private static Task ArchiveAsync(IKernelUnderTest kernel) => kernel.GivenAsync(Ann, new ArchiveCompany(Id()));

    private static WriteMemo Memo(string key = "m") => new(Id(), key, "memo");

    private static Task<Guid> AskAsync(IKernelUnderTest kernel, params Command[] commands) => AskAsync(kernel, Ann, commands);

    private static async Task<Guid> AskAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var asked = await kernel.Kernel.ExecuteAsync(who, new CommandPlan(Id(), commands), Ct);
        Assert.False(asked.Committed);
        return asked.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"Given: the plan must wait for approval, got {Canon.Json(asked.Errors)}.");
    }

    private static Command Answer(bool approve, Guid approval) =>
        approve ? new ApproveApproval(Id(), approval) : new RejectApproval(Id(), approval, RejectionReason.NotNeeded);

    private static async Task<bool> ArchivedAsync(IKernelUnderTest kernel) =>
        (await kernel.StateAsync<CompanyArchiveState>(CompanyArchive.RecordOf(Ctx.Company)))?.Archived == true;

    private static async Task<ApprovalStatus?> StatusAsync(IKernelUnderTest kernel, Guid approval) =>
        (await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approval)))?.Status;

    /// <summary>Simulates, then executes; the two agree, and the simulation wrote nothing.</summary>
    private static async Task<ExecutionResult> RunAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var before = await Canon.StateAsync(kernel);
        var plan = CommandPlan.Of(commands);
        var simulated = await kernel.Kernel.SimulateAsync(who, plan, Ct);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        var executed = await kernel.Kernel.ExecuteAsync(who, plan, Ct);
        Assert.Equal((executed.Succeeded, Canon.Json(executed.Errors)), (simulated.Succeeded, Canon.Json(simulated.Errors)));
        Assert.Equal(Canon.Json(executed.Events.Select(e => e.Event).ToArray()), Canon.Json(simulated.Events.Select(e => e.Event).ToArray()));
        return executed;
    }

    private static async Task CommitsAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var result = await RunAsync(kernel, who, commands);
        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
    }

    private static async Task<TypedError> RefusedAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var before = await Canon.StateAsync(kernel);
        var result = await RunAsync(kernel, who, commands);
        Assert.False(result.Committed);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        return Assert.Single(result.Errors);
    }

    private static void IsArchived(TypedError error, Command command) => Assert.Equal(
        (CompanyArchiveErrorCodes.Archived, "company-not-archived", ContractNameAttribute.Of(command.GetType())),
        (error.Code, error.Rule, error.Args?["command"]));

    [Fact]
    public async Task CA65_a_waiting_request_to_unarchive_is_approved_while_the_company_is_archived()
    {
        // [SCENARIO] CA65
        await using var kernel = await StartAsync();
        await ArchiveAsync(kernel);
        var approval = await AskAsync(kernel, new UnarchiveCompany(Id()));
        Assert.True(await ArchivedAsync(kernel));
        var approve = Answer(true, approval);

        await CommitsAsync(kernel, Ben, approve);

        Assert.False(await ArchivedAsync(kernel));
        Assert.Equal(ApprovalStatus.Approved, await StatusAsync(kernel, approval));
        Assert.Equal(new ApprovalApproved(approval, BenActor), Assert.Single(await kernel.EventsOfAsync<ApprovalApproved>()).Event);

        // Archived again: the same command is a duplicate and unarchives nothing, and a new request waits, since the rule stands.
        await ArchiveAsync(kernel);
        Assert.True((await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(approve), Ct)).Succeeded);
        Assert.True(await ArchivedAsync(kernel));
        Assert.Single(await kernel.EventsOfAsync<ApprovalApproved>());
        Assert.NotEqual(approval, await AskAsync(kernel, new UnarchiveCompany(Id())));
        Assert.True(await ArchivedAsync(kernel));
    }

    [Fact]
    public async Task CA66_a_rejected_request_leaves_the_company_archived_and_another_can_be_asked_for()
    {
        // [SCENARIO] CA66
        await using var kernel = await StartAsync();
        await ArchiveAsync(kernel);
        var first = await AskAsync(kernel, new UnarchiveCompany(Id()));

        await CommitsAsync(kernel, Ben, Answer(false, first));

        Assert.Equal(ApprovalStatus.Rejected, await StatusAsync(kernel, first));
        Assert.True(await ArchivedAsync(kernel));
        await CommitsAsync(kernel, Ben, Answer(true, await AskAsync(kernel, new UnarchiveCompany(Id()))));
        Assert.False(await ArchivedAsync(kernel));
    }

    [Theory]
    [InlineData("unarchive, memo")]
    [InlineData("memo, unarchive")]
    [InlineData("unarchive, unarchive")]
    [InlineData("memo")]
    [InlineData("approve the unarchiving, memo")]
    public async Task CA67_a_request_that_is_not_the_unarchiving_alone_stays_refused(string request)
    {
        // [SCENARIO] CA67: asked for before the company was archived, so each of them waits. Ben asks for the second, since nobody wraps their own.
        await using var kernel = await StartAsync();
        var alone = await AskAsync(kernel, new UnarchiveCompany(Id()));
        var other = await AskAsync(kernel, Ben, [.. request.Split(", ").Select(step => (Command)(step switch
        {
            "unarchive" => new UnarchiveCompany(Id()),
            "memo" => Memo(),
            _ => new ApproveApproval(Id(), alone),
        }))]);
        await ArchiveAsync(kernel);

        foreach (var approve in new[] { true, false })
        {
            var answer = Answer(approve, other);
            IsArchived(await RefusedAsync(kernel, Cy, answer), answer);
            Assert.Equal(ApprovalStatus.Pending, await StatusAsync(kernel, other));
        }

        Assert.True(await ArchivedAsync(kernel));
        await CommitsAsync(kernel, Cy, Answer(true, alone));
        await CommitsAsync(kernel, Cy, Answer(false, other));
    }

    [Theory]
    [InlineData("asker", ApprovalErrorCodes.SelfApproval)]
    [InlineData("agent", ApprovalErrorCodes.PersonRequired)]
    [InlineData("not signed in", CompanyArchiveErrorCodes.UnarchiveNeedsPerson)]
    public async Task CA68_the_rules_on_who_approves_hold(string who, string code)
    {
        // [SCENARIO] CA68: the person is told what is wrong, not that the company is archived.
        await using var kernel = await StartAsync();
        await ArchiveAsync(kernel);
        var approval = await AskAsync(kernel, new UnarchiveCompany(Id()));
        var context = who switch { "asker" => Ann, "agent" => Bot2, _ => Ben with { SignedInAt = null } };

        Assert.Equal(code, (await RefusedAsync(kernel, context, Answer(true, approval))).Code);

        Assert.True(await ArchivedAsync(kernel));
        Assert.Equal(ApprovalStatus.Pending, await StatusAsync(kernel, approval));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CA69_an_answered_request_does_not_unarchive_the_company_again(bool approve)
    {
        // [SCENARIO] CA69
        await using var kernel = await StartAsync();
        await ArchiveAsync(kernel);
        var approval = await AskAsync(kernel, new UnarchiveCompany(Id()));
        await CommitsAsync(kernel, Ben, Answer(true, approval));
        await ArchiveAsync(kernel);

        var again = Answer(approve, approval);
        IsArchived(await RefusedAsync(kernel, Cy, again), again);

        Assert.True(await ArchivedAsync(kernel));
        var unknown = Answer(approve, Id());
        IsArchived(await RefusedAsync(kernel, Cy, unknown), unknown);
    }

    [Fact]
    public async Task CA70_the_steps_after_the_approval_run_in_the_unarchived_company()
    {
        // [SCENARIO] CA70: here a memo needs no approval, so Ben's plan runs at once.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("unarchive", ActorKind.Person, "company.unarchive", AutonomyLevel.ApprovalRequired));
        await ArchiveAsync(kernel);
        var approval = await AskAsync(kernel, new UnarchiveCompany(Id()));
        var memo = Memo();

        IsArchived(await RefusedAsync(kernel, Ben, memo, Answer(true, approval)), memo);
        Assert.Equal(ApprovalStatus.Pending, await StatusAsync(kernel, approval));

        await CommitsAsync(kernel, Ben, Answer(true, approval), memo);
        Assert.False(await ArchivedAsync(kernel));
        Assert.Single(await kernel.EventsOfAsync<MemoWritten>());
    }

    [Fact]
    public async Task An_archived_company_accepts_an_answer_exactly_when_the_request_is_the_unarchiving_alone()
    {
        // [INVARIANT] #885: random requests, answered at random while the company is archived.
        var requests = Gen.Bool.Array[1, 3].Select(Gen.Bool);
        await Check.SampleAsync(requests, async sample =>
        {
            var (steps, approve) = sample;
            await using var kernel = await StartAsync();
            var approval = await AskAsync(kernel, [.. steps.Select((unarchive, i) => unarchive ? (Command)new UnarchiveCompany(Id()) : Memo("m" + i))]);
            await ArchiveAsync(kernel);
            var answer = Answer(approve, approval);

            if (steps is [true])
            {
                await CommitsAsync(kernel, Ben, answer);
                Assert.Equal(!approve, await ArchivedAsync(kernel));
            }
            else
            {
                IsArchived(await RefusedAsync(kernel, Ben, answer), answer);
                Assert.True(await ArchivedAsync(kernel));
            }
        }, iter: budget.Iterations, threads: 1);
    }
}

public sealed class InMemoryUnarchiveApprovalScenarios() : UnarchiveApprovalScenarios(Build(out var clock), clock, new PropertyBudget(Iterations: 60, MaxLength: 3, Threads: 1))
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresUnarchiveApprovalScenarios(PostgresServer server)
    : UnarchiveApprovalScenarios(Build(server, out var clock), clock, new PropertyBudget(Iterations: 10, MaxLength: 3, Threads: 1))
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
