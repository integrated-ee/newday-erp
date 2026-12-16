using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/slice-4/period-close.md decision 18 (#318, reviewer M1) with costing.md "The worker" (COST74): a refused
/// <c>cost.adjust</c> stops its item and location until the next movement or period event (outcome Refused), while a
/// failure the worker throws is redelivered by the subscriber. <c>kernel.locks-exhausted</c> is a condition of that
/// moment, "as with a conflict", and its refusal is not stored: the worker must not end the event with a Refused outcome
/// for it (that would leave a quiet item pending, and so period close blocked, until some later movement), but throw for
/// the redelivery or retry by itself.
/// </summary>
public sealed class LocksExhaustedCostingTests
{
    private static bool IsCostAdjust(CommandPlan plan) => plan.Commands.Any(c => ContractNameAttribute.Of(c.GetType()) == "cost.adjust");

    [Fact]
    public async Task A_locks_exhausted_cost_adjust_is_not_a_refused_outcome_and_the_item_gets_costed()
    {
        // [SCENARIO] G10: ST-1 costed; ST-2 committed while the worker is stopped. A worker whose kernel answers its first
        // cost.adjust kernel.locks-exhausted is handed ST-2's movement. No attempt is reported Refused for it; either the
        // worker throws (nothing written, F at SHOP still at position 1) and the redelivery of the same event costs ST-2,
        // or it retried by itself. Either way F at SHOP ends costed to version 2 and not pending.
        var costing = NewCosting(G10St1());
        Assert.Equal(1L, costing.Position(F, Shop)); // Test setup: ST-1 is costed.
        costing.Stop();
        _ = costing.Run(G10St2());
        Assert.True(costing.Pending(F, Shop)); // Test setup: ST-2 waits for the worker.
        var movement = costing.Kernel.Log.Last(e => e.Event is StockMovementPosted);
        var locks = new LocksExhaustedKernel(costing.Kernel, IsCostAdjust);
        var worker = new CostingWorker(locks, costing.Kernel, TestContexts.Default.Tenant);

        IReadOnlyList<CostBatchAttempt>? attempts = null;
        var thrown = await Record.ExceptionAsync(async () => attempts = await worker.HandleAsync(movement, TestContext.Current.CancellationToken));

        Assert.Equal(1, locks.Refusals); // Test setup: a cost.adjust was answered locks-exhausted.
        if (thrown is not null)
        {
            Assert.Equal(1L, costing.Position(F, Shop));
            var again = await worker.HandleAsync(movement, TestContext.Current.CancellationToken);
            Assert.Contains(again, a => a.Outcome == CostBatchOutcome.Committed && a.ItemNo == F && a.LocationCode == Shop && a.ToVersion == 2L);
        }
        else
        {
            // Not thrown: the subscriber will not redeliver this event, so the worker must have costed the item by itself.
            Assert.DoesNotContain(attempts!, a => a.Outcome == CostBatchOutcome.Refused);
            Assert.DoesNotContain(attempts!, a => a.Error?.Code == KernelErrorCodes.LocksExhausted);
        }

        Assert.Equal(2L, costing.Position(F, Shop));
        Assert.False(costing.Pending(F, Shop));
    }
}

/// <summary>
/// A kernel that answers the first <paramref name="times"/> executions of a plan <paramref name="when"/> matches with the
/// PostgreSQL kernel's <c>kernel.locks-exhausted</c> refusal (period-close decision 18: field null, rule
/// <c>lock-table-full</c>, args <c>command</c> and <c>locks</c>; nothing written, not stored), and passes every other
/// call to <paramref name="inner"/>.
/// </summary>
internal sealed class LocksExhaustedKernel(IKernel inner, Func<CommandPlan, bool> when, int times = 1) : IKernel
{
    private readonly object _gate = new();
    private int _refusals;

    /// <summary>How many executions were answered locks-exhausted.</summary>
    public int Refusals
    {
        get
        {
            lock (_gate)
            {
                return _refusals;
            }
        }
    }

    /// <inheritdoc />
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    /// <inheritdoc />
    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_refusals < times && when(plan))
            {
                _refusals++;
                var command = ContractNameAttribute.Of(plan.Commands[0].GetType()) ?? plan.Commands[0].GetType().Name;
                var error = new TypedError(
                    KernelErrorCodes.LocksExhausted,
                    $"The database could not lock everything {command} needs at this moment. Nothing was saved.",
                    rule: "lock-table-full",
                    args: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = command, ["locks"] = 7_900.ToString(CultureInfo.InvariantCulture) });
                return Task.FromResult(new ExecutionResult(plan.PlanId, ExecutionMode.Execute, Committed: false, Duplicate: false, [new StepResult(plan.Commands[0], [], [], [], [error], [])]));
            }
        }

        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}
