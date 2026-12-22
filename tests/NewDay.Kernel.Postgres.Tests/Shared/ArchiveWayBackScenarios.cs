using CsCheck;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md erratum #994, CA72–CA76: a company is not archived while its policy lets no person
/// unarchive it. On both kernels; every archiving is simulated and executed.
/// </summary>
public abstract class ArchiveWayBackScenarios(IKernelFactory factory, PolicyClock clock, PropertyBudget budget)
{
    protected const string Unarchive = "company.unarchive";

    protected static IModule[] Modules() => [new PayTestModule(), new CompanyArchiveModule()];

    /// <summary>A rule for persons; <paramref name="who"/> names one of them.</summary>
    protected static PolicyRule For(string code, string command, AutonomyLevel level, string? who = null, string? condition = null) =>
        Rule(code, ActorKind.Person, command, level, condition, who);

    /// <summary>The company with these rules, which never hold the archiving itself.</summary>
    private async Task<IKernelUnderTest> StartAsync(params PolicyRule[] rules)
    {
        clock.Now = At;
        var kernel = await factory.StartAsync(Modules());
        await kernel.SetPolicyAsync([.. rules, For("archiving", "company.archive", AutonomyLevel.AutoRunSilent)]);
        return kernel;
    }

    protected static async Task<bool> ArchivedAsync(IKernelUnderTest kernel) =>
        (await kernel.StateAsync<CompanyArchiveState>(CompanyArchive.RecordOf(Ctx.Company)))?.Archived == true;

    /// <summary>Simulates, then executes, the archiving by Ann; the two agree, and it is committed exactly when nothing refuses it.</summary>
    private static async Task<ExecutionResult> ArchiveAsync(IKernelUnderTest kernel)
    {
        var plan = CommandPlan.Of(new ArchiveCompany(Id()));
        var simulated = await kernel.Kernel.SimulateAsync(Ann, plan, Ct);
        Assert.False(await ArchivedAsync(kernel));
        var executed = await kernel.Kernel.ExecuteAsync(Ann, plan, Ct);
        Assert.Equal((Canon.Json(executed.Errors), Canon.Json(executed.Warnings)), (Canon.Json(simulated.Errors), Canon.Json(simulated.Warnings)));
        Assert.Equal(executed.Committed, executed.Errors.Count == 0);
        Assert.Equal(executed.Committed, await ArchivedAsync(kernel));
        return executed;
    }

    protected static void IsNoWayBack(ExecutionResult result, string rule)
    {
        var error = Assert.Single(result.Errors);
        Assert.Equal(
            ("company.nobody-can-unarchive", (string?)null, "somebody-can-unarchive", rule, "policy.update"),
            (error.Code, error.Field, error.Rule, error.Args?["policyRule"], error.Suggestion?.Command));
    }

    private static void IsArchivedWithWarning(ExecutionResult result, string? rule)
    {
        Assert.True(result.Committed, Canon.Json(result.Errors));
        (string, string?, string?)[] expected = rule is null ? [] : [("company.unarchive-depends-on-policy", "somebody-can-unarchive", rule)];
        Assert.Equal(expected, result.Warnings.Select(w => (w.Code, w.Rule, w.Args?["policyRule"])));
    }

    [Theory]
    [InlineData(Unarchive)]
    [InlineData("company.*")]
    [InlineData("*")]
    public async Task CA72_a_company_no_person_may_unarchive_is_not_archived_until_the_rule_is_changed(string command)
    {
        // [SCENARIO] CA72
        await using var kernel = await StartAsync(For("nobody", command, AutonomyLevel.SuggestOnly));

        IsNoWayBack(await ArchiveAsync(kernel), "nobody");

        await kernel.SetPolicyAsync();
        IsArchivedWithWarning(await ArchiveAsync(kernel), null);
    }

    [Theory]
    [InlineData("a person needs approval", "second")]
    [InlineData("only one named person may", "nobody")]
    [InlineData("a condition decides", "sometimes")]
    [InlineData("a more specific rule lets everyone", null)]
    [InlineData("one named person may not", null)]
    [InlineData("only agents may not", null)]
    public async Task CA73_CA74_a_company_somebody_may_unarchive_is_archived_with_a_warning_when_that_is_not_everybody_alone(string given, string? warned)
    {
        // [SCENARIO] CA73 (a warning) and CA74 (none)
        PolicyRule[] rules = given switch
        {
            "a person needs approval" => [For("second", Unarchive, AutonomyLevel.ApprovalRequired)],
            "only one named person may" => [For("nobody", Unarchive, AutonomyLevel.SuggestOnly), For("ben", Unarchive, AutonomyLevel.AutoRunSilent, "ben")],
            "a condition decides" => [For("sometimes", Unarchive, AutonomyLevel.SuggestOnly, condition: "actor.id == 'cy'")],
            "a more specific rule lets everyone" => [For("all", "*", AutonomyLevel.SuggestOnly), For("this", Unarchive, AutonomyLevel.AutoRunWithNotice)],
            "one named person may not" => [For("cy", Unarchive, AutonomyLevel.SuggestOnly, "cy")],
            _ => [Rule("agents", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly)],
        };
        await using var kernel = await StartAsync(rules);

        IsArchivedWithWarning(await ArchiveAsync(kernel), warned);
    }

    [Fact]
    public async Task CA75_changing_the_policy_is_not_refused_and_counts_for_an_archiving_in_the_same_plan()
    {
        // [SCENARIO] CA75
        await using var kernel = await StartAsync();
        UpdatePolicy Nobody() => new(Id(), [For("nobody", Unarchive, AutonomyLevel.SuggestOnly)]);

        IsNoWayBack(await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(Nobody(), new ArchiveCompany(Id())), Ct), "nobody");
        var saved = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(Nobody()), Ct);

        Assert.True(saved.Committed && saved.Warnings.Count == 0, Canon.Json(saved.Errors));
        IsNoWayBack(await kernel.Kernel.ExecuteAsync(Sys, CommandPlan.Of(new ArchiveCompany(Id())), Ct), "nobody");
    }

    [Fact]
    public async Task A_company_is_archived_exactly_when_the_policy_lets_some_person_unarchive_it()
    {
        // [INVARIANT] #994: asked of the policy itself, before the archiving. Cy is named by no rule, so he stands for everybody else.
        var rule = Gen.Select(Gen.OneOf(Unarchive, "company.*", "*"), Gen.OneOf(Enum.GetValues<AutonomyLevel>()), Gen.OneOf<string?>(null, "ann", "ben"));
        await Check.SampleAsync(rule.Array[0, 5], async rules =>
        {
            await using var kernel = await StartAsync([.. rules.Select((r, i) => For("r" + i, r.Item1, r.Item2, r.Item3))]);
            var levels = new List<AutonomyLevel>();
            foreach (var person in new[] { Ann, Ben, Cy })
            {
                var asked = await kernel.Kernel.SimulateAsync(person, CommandPlan.Of(new UnarchiveCompany(Id())), Ct);
                levels.Add(asked.Policy?.Level ?? AutonomyLevel.AutoRunSilent);
            }

            var result = await ArchiveAsync(kernel);

            Assert.Equal(levels.Exists(l => l != AutonomyLevel.SuggestOnly), result.Committed);
            Assert.Equal(result.Committed && levels[^1] <= AutonomyLevel.ApprovalRequired, result.Warnings.Count == 1);
        }, iter: budget.Iterations, threads: 1);
    }
}

public sealed class InMemoryArchiveWayBackScenarios() : ArchiveWayBackScenarios(Build(out var clock), clock, new PropertyBudget(Iterations: 200, MaxLength: 5, Threads: 1))
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresArchiveWayBackScenarios(PostgresServer server)
    : ArchiveWayBackScenarios(Build(server, out var clock), clock, new PropertyBudget(Iterations: 10, MaxLength: 5, Threads: 1))
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }

    [Fact]
    public async Task CA76_an_archiving_decided_before_the_policy_changes_is_rerun_and_refused()
    {
        // [SCENARIO] CA76: the archiving is decided, the rule commits first on another server, then the archiving commits.
        var clock = new PolicyClock { Now = At };
        var interference = new Interference();
        await using var kernel = await new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock, Hooks = interference.Hooks }).StartAsync(Modules());
        await using var other = await PostgresKernel.CreateAsync(((PostgresUnderTest)kernel).ConnectionString, Modules(), new PostgresKernelOptions { Time = clock }, Ct);
        var archive = new ArchiveCompany(Id());
        interference.Target = archive.CommandId;
        interference.Action = async ct =>
            Assert.True((await other.ExecuteAsync(Ann, CommandPlan.Of(new UpdatePolicy(Id(), [For("nobody", Unarchive, AutonomyLevel.SuggestOnly)])), ct)).Committed);

        var result = await kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(archive), Ct);

        IsNoWayBack(result, "nobody");
        Assert.False(await ArchivedAsync(kernel));
    }
}
