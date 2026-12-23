using System.Text.RegularExpressions;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyFactsKit;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Declares the <c>pay-test.facts</c> of G-PAY; deriving them meets what <paramref name="meets"/> gives (null: nothing), itself
/// or, with <paramref name="inRule"/>, in the provider of a decision rule that it asks.
/// </summary>
public sealed class FaultyFactsModule(Func<Exception?> meets, bool inRule = false) : IModule
{
    private static readonly ProviderSlot<DiscountRequest, DiscountResult> Rule =
        ProviderSlot.Chained<DiscountRequest, DiscountResult>("pay-fault.rule", _ => new(0m));

    public string Name => "pay-fault";

    public void Register(IModuleBuilder builder)
    {
        if (inRule)
        {
            builder
                .DecisionRule(Rule, RuleToys.T("Asked by a figure", "Küsib näitaja"), RuleToys.T("Its provider may fail.", "Selle pakkuja võib tõrkuda."))
                .Provide(Rule, new Step(meets))
                .PolicyFacts(new Deriver(() => null, asks: true));
        }
        else
        {
            builder.PolicyFacts(new Deriver(meets, asks: false));
        }
    }

    private sealed class Step(Func<Exception?> meets) : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads) =>
            meets() is { } fault ? throw fault : previous;
    }

    private sealed class Deriver(Func<Exception?> meets, bool asks) : IPolicyFacts<Pay, PayTestFacts>
    {
        private readonly PayFacts.Deriver _ordinary = new();

        public PayTestFacts Derive(Pay decided, IReadContext reads)
        {
            if (asks)
            {
                reads.Provide(Rule, new DiscountRequest(reads.Context.Company, "C1"));
            }

            return meets() is { } fault ? throw fault : _ordinary.Derive(decided, reads);
        }
    }
}

/// <summary>
/// Spec docs/specs/policy-order-totals.md POT64 and POT65 (#1049) on both kernels, POT66 on PostgreSQL: a fault of the
/// platform met while a policy's figures are computed leaves the kernel as it leaves a handler; what is the derivation's own
/// failure stays <c>kernel.policy-facts-failed</c>.
/// </summary>
public abstract class PolicyFactsFaultScenarios(IKernelFactory factory, PolicyClock clock)
{
    protected Queue<Exception> Faults { get; } = new();

    protected async Task<IKernelUnderTest> StartAsync(bool inRule = false)
    {
        clock.Now = At;
        var kernel = await factory.StartAsync([.. FactsModules(facts: false), new FaultyFactsModule(() => Faults.TryDequeue(out var fault) ? fault : null, inRule)]);
        await kernel.GivenAsync(ReceiptSeries());
        await kernel.SetPolicyAsync(FeeBig);
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        return kernel;
    }

    private static Exception Fault(string kind) => kind switch
    {
        "database" => new NpgsqlException("the connection is gone"),
        "timeout" => new TimeoutException("the database did not answer in time"),
        _ => new PersonalDataKeyMissingException("the key is gone"),
    };

    [Theory]
    [InlineData("database")]
    [InlineData("timeout")]
    [InlineData("lost key")]
    public async Task POT64_a_fault_of_the_platform_leaves_the_kernel_and_the_same_plan_is_judged_when_it_is_gone(string kind)
    {
        // [SCENARIO] POT64, the command itself
        await using var kernel = await StartAsync();
        var plan = CommandPlan.Of(PayA(96m));
        var before = await kernel.WrittenAsync();
        var fault = Fault(kind);

        Faults.Enqueue(fault);
        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.Kernel.SimulateAsync(Bot, plan, Ct)));
        Faults.Enqueue(fault);
        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.Kernel.ExecuteAsync(Bot, plan, Ct)));
        Assert.Equal(before, await kernel.WrittenAsync());

        var again = await kernel.Kernel.ExecuteAsync(Bot, plan, Ct);
        Assert.Empty(again.Errors);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "fee-big"), (again.Policy?.Level, again.Policy?.Rule));
        Assert.NotNull(again.Policy?.ApprovalId);
    }

    [Theory]
    [InlineData("database")]
    [InlineData("timeout")]
    [InlineData("lost key")]
    public async Task POT64_a_fault_while_an_approval_runs_leaves_it_pending_and_the_same_approval_runs_when_it_is_gone(string kind)
    {
        // [SCENARIO] POT64, the approval's run
        await using var kernel = await StartAsync();
        var asked = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(96m)), Ct);
        var approvalId = Assert.NotNull(asked.Policy?.ApprovalId);
        var approve = CommandPlan.Of(new ApproveApproval(Id(), approvalId));
        var before = await kernel.WrittenAsync();
        var fault = Fault(kind);

        Faults.Enqueue(fault);
        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.Kernel.SimulateAsync(Ben, approve, Ct)));
        Faults.Enqueue(fault);
        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.Kernel.ExecuteAsync(Ben, approve, Ct)));
        Assert.Equal(before, await kernel.WrittenAsync());
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);

        var again = await kernel.Kernel.ExecuteAsync(Ben, approve, Ct);
        Assert.True(again.Committed, Canon.Json(again.Errors));
        Assert.Single(await kernel.EventsOfAsync<Paid>());
    }

    [Theory]
    [InlineData("database")]
    [InlineData("timeout")]
    [InlineData("lost key")]
    public async Task POT64_a_fault_met_by_a_decision_rule_that_a_figure_asks_leaves_the_kernel_too(string kind)
    {
        // [SCENARIO] POT64, through a rule: neither the rule's provider (RB46) nor the figures are blamed.
        await using var kernel = await StartAsync(inRule: true);
        var plan = CommandPlan.Of(PayA(96m));
        var before = await kernel.WrittenAsync();
        var fault = Fault(kind);

        Faults.Enqueue(fault);
        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.Kernel.SimulateAsync(Bot, plan, Ct)));
        Faults.Enqueue(fault);
        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.Kernel.ExecuteAsync(Bot, plan, Ct)));
        Assert.Equal(before, await kernel.WrittenAsync());

        var again = await kernel.Kernel.ExecuteAsync(Bot, plan, Ct);
        Assert.Empty(again.Errors);
        Assert.NotNull(again.Policy?.ApprovalId);
    }

    [Fact]
    public async Task POT65_a_pattern_that_takes_too_long_stays_the_failure_of_the_figures()
    {
        // [SCENARIO] POT65
        await using var kernel = await StartAsync();
        var before = await kernel.WrittenAsync();
        Faults.Enqueue(new RegexMatchTimeoutException());

        var result = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(96m)), Ct);

        Assert.Equal(FactsFailed, SingleError(result).Error.Code);
        Assert.Equal(before, await kernel.WrittenAsync());
    }
}

public sealed class InMemoryPolicyFactsFaultScenarios() : PolicyFactsFaultScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPolicyFactsFaultScenarios(PostgresServer server) : PolicyFactsFaultScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }

    [Fact]
    public async Task POT66_a_conflict_met_while_the_figures_are_computed_runs_the_plan_again()
    {
        // [SCENARIO] POT66
        await using var kernel = await StartAsync();
        var postgres = Assert.IsType<PostgresKernel>(kernel.Kernel);
        var reruns = postgres.Reruns;
        Faults.Enqueue(new PostgresException("the database says no", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure));

        var result = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(96m)), Ct);

        Assert.Empty(result.Errors);
        Assert.NotNull(result.Policy?.ApprovalId);
        Assert.Equal(1, postgres.Reruns - reruns);
    }
}
