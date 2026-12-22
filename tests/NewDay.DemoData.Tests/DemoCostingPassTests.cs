using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;

namespace NewDay.DemoData.Tests;

/// <summary>
/// docs/specs/demo-data.md 2.5, "Refusals": an item whose costing throws stops the run with <c>demo.costing-refused</c>, which names
/// it; of several that fail on one event, which the worker throws together (#927), the first. The history and the reads are
/// stand-ins, so no company is built.
/// </summary>
public sealed class DemoCostingPassTests
{
    [Theory]
    [InlineData("FILTER SHOP", 2)]
    [InlineData("FILTER SHOP", 2, 3)]
    [InlineData("FILTER STORE", 3)]
    public async Task An_item_that_fails_stops_the_pass_and_is_named_the_first_of_several(string subject, params int[] failing)
    {
        // One cost.applied of MAIN wakes SHOP and STORE: the worker's first read is MAIN's, the second SHOP's, the third STORE's.
        var company = new CompanyId(Guid.NewGuid());
        var command = new AdjustCost(Guid.NewGuid(), "FILTER", "MAIN");
        var applied = new CostApplied("FILTER", "MAIN", 1, 1, new DateOnly(2026, 9, 1), null, null, [], [], [new("FILTER", "SHOP"), new("FILTER", "STORE")]);
        var stream = InventoryStreams.Cost(company, "FILTER", "MAIN");
        var result = new ExecutionResult(Guid.NewGuid(), ExecutionMode.Execute, Committed: true, Duplicate: false, [new StepResult(command, [new EmittedEvent(stream, applied)], [], [], [], [])]);
        var history = DispatchProxy.Create<IKernelHistory, OneEvent>();
        ((OneEvent)history).Recorded = new RecordedEvent(stream, 1, 1, command.CommandId, "cost.applied", applied, DateTimeOffset.UnixEpoch);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));
        var pass = new DemoCostingPass(kernel, new FailingReads(kernel, failing), history, TestContexts.Default.Tenant, new DemoClock(), new ExplainService(kernel.Catalog, kernel));

        var refused = await pass.RunAsync([result], new DateOnly(2026, 9, 1), DateTimeOffset.UnixEpoch, Demo.Ct);

        Assert.Equal("demo.costing-refused", refused?.Code);
        Assert.Equal(("inventory.costing", subject, $"read {failing[0]} failed"), (refused!.Args!["worker"], refused.Args["subject"], refused.Args["errors"]));
        Assert.Empty(kernel.Log);
    }

    /// <summary>Committed reads whose n-th calls fail.</summary>
    private sealed class FailingReads(ICommittedReads inner, int[] failing) : ICommittedReads
    {
        private int _calls;

        public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default) =>
            failing.Contains(++_calls) ? throw new InvalidOperationException($"read {_calls} failed") : inner.ReadCommittedAsync(context, read, cancellationToken);
    }

    /// <summary>A history of one event, found by its command.</summary>
    public class OneEvent : DispatchProxy
    {
        public RecordedEvent? Recorded { get; set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name == nameof(IKernelHistory.FindEventsAsync)
            ? Task.FromResult<IReadOnlyList<RecordedEvent>>([Recorded!])
            : throw new NotSupportedException(targetMethod?.Name);
    }
}
