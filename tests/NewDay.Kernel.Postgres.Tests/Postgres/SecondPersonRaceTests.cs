using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;
using static NewDay.Kernel.Postgres.Tests.SecondPersonKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/second-person-setting.md SP25 (#1107), as PE55: a second person is required again on another app server after a plan
/// was decided without one and before it commits. The setting is a recorded read, so the plan is decided again. The vendor's
/// confirmation is in <c>VendorSecondPersonPostgresTests</c>.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SecondPersonRaceTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private readonly List<PostgresKernel> _kernels = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    /// <summary>Two kernels on one new database, the second person turned off; the first has the between-phases hook.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartOffAsync(params PolicyRule[] rules)
    {
        var clock = new PolicyClock { Now = At };
        var connectionString = await server.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), new PostgresKernelOptions { Time = clock, Hooks = _interference.Hooks }, Ct);
        _kernels.Add(kernel);
        var other = await PostgresKernel.CreateAsync(connectionString, Modules(), new PostgresKernelOptions { Time = clock }, Ct);
        _kernels.Add(other);
        if (rules.Length > 0)
        {
            var saved = await kernel.ExecuteAsync(Ann, CommandPlan.Of(new UpdatePolicy(Id(), rules)), Ct);
            Assert.True(saved.Committed, Canon.Json(saved.Errors));
        }

        await kernel.SetSecondPersonAsync(false);
        return (kernel, other);
    }

    /// <summary>Executes Ann's plan; the second person is required again between its decision and its commit.</summary>
    private async Task<ExecutionResult> RacedAsync(PostgresKernel kernel, PostgresKernel other, params Command[] commands)
    {
        var plan = new CommandPlan(Id(), commands);
        _interference.Target = plan.PlanId;
        _interference.Action = _ => other.SetSecondPersonAsync(true);
        var result = await kernel.ExecuteAsync(Ann, plan, Ct);
        Assert.True(await kernel.StateAsync<SecondPersonState>(TheRecord, Ct) is { Required: true }, "The setting must have changed in between.");
        return result;
    }

    private static async Task<ApprovalStatus?> StatusAsync(PostgresKernel kernel, Guid approval) =>
        (await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approval), Ct))?.Status;

    [Theory]
    [InlineData(false)] // As SP6: her agent's request.
    [InlineData(true)] // As SP11: her agent's request inside Ben's.
    public async Task SP25_an_approval_decided_while_it_was_off_is_decided_again(bool nested)
    {
        // [SCENARIO] SP25, [INVARIANT] nothing commits on a setting that no longer holds.
        var (kernel, other) = await StartOffAsync(HoldMemos);
        var inner = await kernel.AskAsync(BotFromEmail, BankChange());
        var approval = nested ? await kernel.AskAsync(Ben, Approve(inner), Memo()) : inner;

        var result = await RacedAsync(kernel, other, Approve(approval));

        Assert.False(result.Committed);
        IsSelfApproval(Assert.Single(result.Errors));
        Assert.Equal((ApprovalStatus.Pending, ApprovalStatus.Pending), (await StatusAsync(kernel, approval), await StatusAsync(kernel, inner)));
        Assert.DoesNotContain(await kernel.ReadLogAsync(Ct), e => e.Event is ApprovalApproved or BankChanged or MemoWritten);
    }

    [Fact]
    public async Task SP25_a_plan_of_ones_own_is_not_stored_when_it_no_longer_may_hold_the_approval()
    {
        // Decision 5 on SP24: the plan would have waited.
        var (kernel, other) = await StartOffAsync(HoldMemos);
        var inner = await kernel.AskAsync(BotFromEmail, BankChange());

        var result = await RacedAsync(kernel, other, Approve(inner), Memo());

        Assert.False(result.Committed);
        IsSelfApproval(Assert.Single(result.Errors));
        Assert.Single(await kernel.ReadLogAsync(Ct), e => e.Event is ApprovalRequested);
        Assert.Equal(ApprovalStatus.Pending, await StatusAsync(kernel, inner));
    }

    [Fact]
    public async Task SP25_archiving_decided_while_it_was_off_warns_when_it_is_on_again()
    {
        // Decisions 5 and 11: the missing warning relied on the setting too.
        var (kernel, other) = await StartOffAsync(Rule("second", ActorKind.Person, "company.unarchive", AutonomyLevel.ApprovalRequired));

        var result = await RacedAsync(kernel, other, new ArchiveCompany(Id()));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(CompanyArchiveErrorCodes.UnarchiveDependsOnPolicy, Assert.Single(result.Warnings).Code);
    }
}
