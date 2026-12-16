using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/slice-4/period-close.md decision 18 (#318, reviewer M1): <c>kernel.locks-exhausted</c> depends on other
/// transactions at that moment, "as with a conflict", so callers that record refusals for good must tell it apart from
/// a refusal of the command. <see cref="ExecutionResult.IsTransient"/> is the shared predicate (SIGNATURES-318.md): true
/// for a result refused <c>kernel.locks-exhausted</c>; false for a commit, a duplicate, a simulation and every other
/// refusal, <c>kernel.plan-too-large</c> included (decision 17: deterministic, the same plan is refused again).
/// </summary>
public sealed class TransientResultTests
{
    private static Guid Id() => Guid.NewGuid();

    private static InMemoryKernel Accounts()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new ToyModule()]));
        foreach (var command in new Command[] { new OpenAccount(Id(), "A1", "Alice"), new OpenAccount(Id(), "B1", "Bob"), new Deposit(Id(), "A1", 50m) })
        {
            Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Committed);
        }

        return kernel;
    }

    private static ExecutionResult RefusedWith(CommandPlan plan, int step, TypedError error) => new(
        plan.PlanId,
        ExecutionMode.Execute,
        Committed: false,
        Duplicate: false,
        [.. plan.Commands.Take(step + 1).Select((c, i) => new StepResult(c, [], [], [], i == step ? [error] : [], []))]);

    [Fact]
    public void A_locks_exhausted_refusal_is_transient()
    {
        // [SCENARIO] Decision 18's refusal as the PostgreSQL kernel answers it (field null, rule lock-table-full, args
        // command and locks; not committed).
        var plan = CommandPlan.Of(new Deposit(Id(), "A1", 10m));

        var result = LocksExhaustedKernel.Refusal(plan);

        Assert.Equal((KernelErrorCodes.LocksExhausted, (string?)null, "lock-table-full"), (Assert.Single(result.Errors).Code, result.Errors[0].Field, result.Errors[0].Rule));
        Assert.False(result.Committed || result.Succeeded);
        Assert.True(result.IsTransient);
    }

    [Fact]
    public void A_locks_exhausted_error_on_a_later_step_still_makes_the_result_transient()
    {
        // [UNIT] The predicate looks at every error of the result, not only the first step's: the whole plan rolled back.
        var plan = CommandPlan.Of(new Deposit(Id(), "A1", 10m), new Deposit(Id(), "B1", 5m));
        var error = Assert.Single(LocksExhaustedKernel.Refusal(plan).Errors);

        Assert.True(RefusedWith(plan, 1, error).IsTransient);
    }

    [Fact]
    public void A_plan_too_large_refusal_is_not_transient()
    {
        // [SCENARIO] Decision 17: the footprint refusal is the same on every retry and in the simulation; recording it is
        // right, so it is not transient.
        var plan = CommandPlan.Of(new Deposit(Id(), "A1", 10m));
        var error = new TypedError(
            KernelErrorCodes.PlanTooLarge,
            "toy.deposit needs more than 20 records at once, the most one plan may touch. Nothing was saved.",
            rule: "plan-footprint",
            args: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = "toy.deposit", ["limit"] = "20" });

        Assert.False(RefusedWith(plan, 0, error).IsTransient);
    }

    [Fact]
    public void A_refusal_of_the_command_is_not_transient()
    {
        // [UNIT] A real refusal from the kernel (toy.insufficient-funds) is the command's own: not transient.
        var kernel = Accounts();

        var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(new Transfer(Id(), "A1", "B1", 80m)));

        Assert.Equal("toy.insufficient-funds", Assert.Single(refused.Errors).Code);
        Assert.False(refused.IsTransient);
    }

    [Fact]
    public void A_commit_a_duplicate_and_a_simulation_are_not_transient()
    {
        // [UNIT] Nothing that succeeded, or is a stored result, or was only simulated is transient.
        var kernel = Accounts();
        var plan = CommandPlan.Of(new Deposit(Id(), "A1", 10m));

        var simulated = kernel.Simulate(TestContexts.Default, plan);
        var committed = kernel.Execute(TestContexts.Default, plan);
        var duplicate = kernel.Execute(TestContexts.Default, plan);

        Assert.True(committed.Committed && duplicate.Duplicate && simulated.Succeeded);
        Assert.False(simulated.IsTransient);
        Assert.False(committed.IsTransient);
        Assert.False(duplicate.IsTransient);
    }
}
