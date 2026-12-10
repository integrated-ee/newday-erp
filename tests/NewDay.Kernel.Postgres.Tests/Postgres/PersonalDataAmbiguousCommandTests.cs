using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD80 (decision 12 (z)): an approval's stored command is sealed as the type its
/// contract name resolves to. When the registry the kernel resolves names with cannot map the name to exactly the type of
/// the step being stored - here two catalogs built in this process register <c>pd-ambiguous.register</c> for different
/// types - creating the approval fails loudly (an exception or a typed refusal, simulated and executed) and stores nothing:
/// no approval, and on PostgreSQL no plaintext of its input. A command whose name only one type registers waits for
/// approval as usual (the control).
/// </summary>
/// <remarks>
/// Written at the kernel level with toy modules whose contract names no other test uses: the ambiguity a second catalog
/// leaves in the process cannot reach the shipped modules' commands (the host's test modules already register
/// <c>customer.create</c>, <c>company.create</c> and <c>sales.post-invoice</c> for their own types).
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PersonalDataAmbiguousCommandTests(PostgresServer server)
{
    private const string AmbiguousName = "Urmas Udras";

    private const string UniqueName = "Viivi Vaher";

    /// <summary>What a run did: its result, or what it threw.</summary>
    private sealed record Outcome(ExecutionResult? Result, Exception? Thrown);

    private async Task<(IKernelUnderTest Kernel, string? Database)> StartAsync(string kind, PolicyClock clock)
    {
        // The other catalog first: from here on this process has two types under pd-ambiguous.register.
        Assert.NotNull(ModuleCatalog.Build([new PdModule(), new PdAmbiguousOtherModule()]));
        IModule[] modules = [new PdModule(), new PdAmbiguousModule()];
        if (kind == "memory")
        {
            var memory = new InMemoryKernel(ModuleCatalog.Build(modules), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
            return (new InMemoryUnderTest(memory), null);
        }

        var database = await server.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, modules, new PostgresKernelOptions { Time = clock, ErasureLog = new InMemoryPersonalDataErasureLog() }, Ct);
        return (new PostgresUnderTest(pg, database), database);
    }

    private static async Task<Outcome> OutcomeAsync(Func<Task<ExecutionResult>> run)
    {
        try
        {
            return new Outcome(await run(), null);
        }
#pragma warning disable CA1031 // Any exception is the loud failure PD80 accepts; the assertions check that nothing was stored.
        catch (Exception e)
#pragma warning restore CA1031
        {
            return new Outcome(null, e);
        }
    }

    /// <summary>An exception, or a refusal with a typed error and no pending approval.</summary>
    private static void AssertLoud(string what, Outcome outcome)
    {
        if (outcome.Thrown is not null)
        {
            return;
        }

        var result = outcome.Result!;
        Assert.False(result.Committed, $"The {what} approval of a command whose name resolves to another type must fail loudly, but it committed.");
        Assert.True(
            result.Policy?.ApprovalId is null,
            $"The {what} plan must not wait for approval (its stored command cannot be read as its own type), but it got approval {result.Policy?.ApprovalId}.");
        Assert.True(result.Errors.Count > 0, $"The {what} refusal must carry a typed error.");
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD80_an_approval_whose_command_name_does_not_resolve_to_exactly_its_type_fails_loudly_and_stores_nothing(string kind)
    {
        // [SCENARIO] PD80: Bot's pd-ambiguous.register needs approval; the name maps to two types in this process.
        var clock = new PolicyClock();
        var (kernel, database) = await StartAsync(kind, clock);
        await using var _ = kernel;
        await kernel.SetPolicyAsync(
            Rule("ambiguous", ActorKind.Agent, PdAmbiguousModule.RegisterName, AutonomyLevel.ApprovalRequired),
            Rule("unique", ActorKind.Agent, PdAmbiguousModule.RegisterUniqueName, AutonomyLevel.ApprovalRequired));
        var plan = CommandPlan.Of(new AmbiguousRegisterPerson(Id(), Guid.NewGuid(), AmbiguousName));

        var simulated = await OutcomeAsync(() => kernel.Kernel.SimulateAsync(Bot, plan, Ct));
        var executed = await OutcomeAsync(() => kernel.Kernel.ExecuteAsync(Bot, plan, Ct));

        AssertLoud("simulated", simulated);
        AssertLoud("executed", executed);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Empty(await kernel.EventsOfAsync<AmbiguousPersonRegistered>());
        if (database is not null)
        {
            Assert.Empty(await DatabaseScan.TablesContainingAsync(database, AmbiguousName, ignoreCase: true));
        }

        // The control: a name only one type registers waits for approval, its input sealed at rest and read as written.
        var unique = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(new UniqueRegisterPerson(Id(), Guid.NewGuid(), UniqueName)), Ct);

        Assert.False(unique.Committed, "Given: Bot's pd-ambiguous.register-unique must wait for approval.");
        Assert.True(unique.Policy?.ApprovalId is not null, $"The control must wait for approval, got {Canon.Json(unique.Errors)}.");
        var approval = await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, unique.Policy!.ApprovalId!.Value));
        Assert.NotNull(approval);
        var step = Assert.Single(approval.Steps);
        Assert.Equal((PdAmbiguousModule.RegisterUniqueName, UniqueName), (step.Command, step.Input.GetProperty("name").GetString()));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        if (database is not null)
        {
            Assert.Empty(await DatabaseScan.TablesContainingAsync(database, UniqueName, ignoreCase: true));
            Assert.Empty(await DatabaseScan.TablesContainingAsync(database, AmbiguousName, ignoreCase: true));
        }
    }
}
