using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md decision 26 (Villem, 9 Dec 2026, #549) on both kernels: the person
/// rule of <c>number-series.define</c> is the kernel's (PlanRunner), so the PostgreSQL kernel refuses and warns exactly as
/// the in-memory one, for a submitted command, a plan and an approval. The worlds are the policy kit's (Ann, her agent Bot,
/// Ben, a plugin, the system; the pay-test module with the receipt series R). The full section 9 on G-NUM is
/// NewDay.Modules.Orders.Tests' NumberingPersonTests; these are its parity cases (RDN97–RDN103).
/// </summary>
public abstract class NumberSeriesPersonScenarios(IKernelFactory factory, PolicyClock clock)
{
    private const string NeedsPerson = "number-series.needs-person";

    private static DefineNumberSeries Define(string code, string prefix, long lastSequence = 0) => new(Id(), code, prefix, 0, lastSequence);

    private async Task<IKernelUnderTest> StartAsync()
    {
        clock.Now = At;
        return await factory.StartPolicyKernelAsync();
    }

    private static Task<NumberSeriesState?> DefinitionAsync(IKernelUnderTest kernel, string code) =>
        kernel.StateAsync<NumberSeriesState>(NumberSeries.Definition(Ctx.Company, code));

    private static void AssertNeedsPerson(ExecutionResult result, string field)
    {
        Assert.False(result.Committed, "The define must be refused number-series.needs-person, but it committed.");
        var error = Assert.Single(result.Errors);
        Assert.Equal((NeedsPerson, field, "person-required"), (error.Code, error.Field, error.Rule));
        Assert.Null(error.Suggestion);
        Assert.Empty(Assert.Single(result.Steps, s => s.Errors.Count > 0).Reads);
        Assert.Empty(result.Numbers);
    }

    [Fact]
    public async Task RDN98_RDN99_RDN101_an_agent_or_a_plugin_is_refused_a_member_or_a_continued_series_and_nothing_is_written()
    {
        // [SCENARIO] RDN98, RDN99, RDN101 (plugin): field code for a member, else lastSequence. This world's prefixes are not
        // indexed, so a person's member define would be refused prefixes-not-indexed by the handler; the person rule comes
        // first (section 9: a refused step reads nothing), so the agent's and the plugin's refusal is still needs-person.
        await using var kernel = await StartAsync();
        var before = await Canon.StateAsync(kernel);
        var member = Define("R.2026", "R-2026-");
        var continued = Define("R2", "R2-", 41);
        var plugin = Define("R.2027", "R-2027-");

        AssertNeedsPerson(await kernel.ExecuteAsync(Bot, member), "code");
        AssertNeedsPerson(await kernel.ExecuteAsync(Bot, continued), "lastSequence");
        AssertNeedsPerson(await kernel.ExecuteAsync(Plug, plugin), "code");

        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [member.CommandId, continued.CommandId, plugin.CommandId], Ct));
        Assert.Null(await DefinitionAsync(kernel, "R2"));
    }

    [Fact]
    public async Task RDN97_RDN101_the_agents_plain_base_the_persons_continued_base_and_the_systems_continued_base_commit()
    {
        // [SCENARIO] RDN97 (the audit names the agent on behalf of the person); RDN101 (person, system).
        await using var kernel = await StartAsync();
        var plain = Define("R2", "R2-");

        var byAgent = await kernel.ExecuteAsync(Bot, plain);
        var byPerson = await kernel.ExecuteAsync(Ann, Define("R3", "R3-", 41));
        var bySystem = await kernel.ExecuteAsync(Sys, Define("R4", "R4-", 9));

        Assert.True(byAgent.Committed, Canon.Json(byAgent.Errors));
        Assert.True(byPerson.Committed, Canon.Json(byPerson.Errors));
        Assert.True(bySystem.Committed, Canon.Json(bySystem.Errors));
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [plain.CommandId], Ct));
        Assert.Equal((BotActor, (Actor?)AnnActor), (audit.Actor, audit.OnBehalfOf));
        Assert.Equal(new NumberSeriesState("R2", "R2-", 0), await DefinitionAsync(kernel, "R2"));
        Assert.Equal(new NumberSeriesState("R4", "R4-", 0), await DefinitionAsync(kernel, "R4"));
    }

    [Fact]
    public async Task RDN100_the_agents_simulation_is_the_persons_plus_the_warning_and_writes_nothing()
    {
        // [SCENARIO] RDN100: the same steps as Ann's simulation; step 0's warnings end with the refusal's error; Ann's have none.
        await using var kernel = await StartAsync();
        var before = await Canon.StateAsync(kernel);
        var plan = CommandPlan.Of(Define("R2", "R2-", 41));

        var person = await kernel.Kernel.SimulateAsync(Ann, plan, Ct);
        var agent = await kernel.Kernel.SimulateAsync(Bot, plan, Ct);

        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.True(agent.Succeeded, Canon.Json(agent.Errors));
        Assert.Equal(Canon.Steps(person), Canon.Steps(agent));
        Assert.Equal(Canon.Json(person.Steps[0].Reads), Canon.Json(agent.Steps[0].Reads));
        Assert.DoesNotContain(person.Warnings, w => w.Code == NeedsPerson);
        Assert.NotEmpty(Assert.Single(agent.Steps).Warnings);
        var warning = agent.Steps[0].Warnings[^1];
        Assert.Equal((NeedsPerson, "lastSequence", "person-required"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal(
            [.. person.Steps[0].Warnings.Select(w => w.Code), NeedsPerson],
            agent.Steps[0].Warnings.Select(w => w.Code).ToArray());
    }

    [Fact]
    public async Task RDN102_an_agents_plan_is_refused_at_the_continued_step_and_its_plain_step_is_not_written()
    {
        // [SCENARIO] RDN102 (one plan, one transaction).
        await using var kernel = await StartAsync();
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(Bot, Define("R2", "R2-"), Define("R3", "R3-", 5));

        AssertNeedsPerson(result, "lastSequence");
        Assert.Equal(2, result.Steps.Count);
        Assert.NotEmpty(result.Steps[1].Errors);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Null(await DefinitionAsync(kernel, "R2"));
    }

    [Fact]
    public async Task RDN103_under_approval_a_plain_define_waits_and_runs_when_approved_and_a_continued_one_never_waits()
    {
        // [SCENARIO] RDN103 (a) and (b): Ben approves (Ann may not approve her own agent's request, PE59).
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("define-approval", ActorKind.Agent, "number-series.*", AutonomyLevel.ApprovalRequired));

        var held = await kernel.ExecuteAsync(Bot, Define("R2", "R2-"));
        Assert.True(held.Policy?.ApprovalId is not null && !held.Committed, Canon.Json(held.Errors));
        var requested = (await kernel.EventsOfAsync<ApprovalRequested>()).Count;
        var before = await Canon.StateAsync(kernel);
        var refused = await kernel.ExecuteAsync(Bot, Define("R3", "R3-", 5));
        var approved = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), held.Policy!.ApprovalId!.Value)), Ct);

        AssertNeedsPerson(refused, "lastSequence");
        Assert.Null(refused.Policy?.ApprovalId);
        Assert.True(approved.Committed && approved.Succeeded, Canon.Json(approved.Errors));
        Assert.Equal(requested, (await kernel.EventsOfAsync<ApprovalRequested>()).Count);
        Assert.Equal(new NumberSeriesState("R2", "R2-", 0), await DefinitionAsync(kernel, "R2"));
        Assert.Null(await DefinitionAsync(kernel, "R3"));
        Assert.NotEqual(before, await Canon.StateAsync(kernel));
    }
}

public sealed class InMemoryNumberSeriesPersonScenarios() : NumberSeriesPersonScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresNumberSeriesPersonScenarios(PostgresServer server) : NumberSeriesPersonScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
