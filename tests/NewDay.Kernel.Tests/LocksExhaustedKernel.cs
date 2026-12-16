using System.Globalization;

namespace NewDay.Kernel.Tests;

/// <summary>
/// A kernel that answers the first <paramref name="times"/> executions of a plan <paramref name="when"/> matches with the
/// PostgreSQL kernel's <c>kernel.locks-exhausted</c> refusal (docs/specs/slice-4/period-close.md decision 18: the
/// transaction is rolled back, nothing is written, the refusal is not stored, so a retry with the same ids runs again),
/// and passes every other call to <paramref name="inner"/>. The in-memory kernel takes no locks, so the condition is
/// injected here, as the existing worker tests inject a thrown exception.
/// </summary>
internal sealed class LocksExhaustedKernel(IKernel inner, Func<CommandPlan, bool> when, int times = 1) : IKernel
{
    private readonly List<Guid> _refused = [];

    /// <summary>The plan ids answered <c>kernel.locks-exhausted</c>, in order.</summary>
    public IReadOnlyList<Guid> Refused
    {
        get
        {
            lock (_refused)
            {
                return [.. _refused];
            }
        }
    }

    /// <summary>The refusal decision 18 specifies: field null, rule <c>lock-table-full</c>, no suggestion, args <c>command</c> and <c>locks</c>.</summary>
    /// <param name="plan">The refused plan.</param>
    /// <param name="locks">The locks the plan needed.</param>
    public static ExecutionResult Refusal(CommandPlan plan, int locks = 7_900)
    {
        var command = ContractNameAttribute.Of(plan.Commands[0].GetType()) ?? plan.Commands[0].GetType().Name;
        var error = new TypedError(
            KernelErrorCodes.LocksExhausted,
            $"The database could not lock everything {command} needs at this moment. Nothing was saved.",
            field: null,
            rule: "lock-table-full",
            suggestion: null,
            args: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = command, ["locks"] = locks.ToString(CultureInfo.InvariantCulture) });
        return new ExecutionResult(plan.PlanId, ExecutionMode.Execute, Committed: false, Duplicate: false, [new StepResult(plan.Commands[0], [], [], [], [error], [])]);
    }

    /// <inheritdoc />
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    /// <inheritdoc />
    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        lock (_refused)
        {
            if (_refused.Count < times && when(plan))
            {
                _refused.Add(plan.PlanId);
                return Task.FromResult(Refusal(plan));
            }
        }

        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}
