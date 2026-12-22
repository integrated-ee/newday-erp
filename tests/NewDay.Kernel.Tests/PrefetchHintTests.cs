using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.PrefetchToyModule;

namespace NewDay.Kernel.Tests;

/// <summary>
/// #786, docs/adr/0047-prefetch-hint.md, in memory: <see cref="IReadContext.Prefetch"/> does nothing by default and nothing
/// in the in-memory kernel, except that the kernels' context refuses null. What it must not change on PostgreSQL is in the
/// PostgreSQL kernel's tests (PrefetchScenarios, PrefetchPostgresTests).
/// </summary>
public sealed class PrefetchHintTests
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static Guid Id() => Guid.NewGuid();

    private static InMemoryKernel Kernel(bool hints = true) => new InMemoryKernel(new PrefetchToyModule(hints))
        .Seed(Cell("a"), new CellAdded("a", 3m), new CellAdded("a", 4m))
        .Seed(Cell("b"), new CellAdded("b", 5m));

    [Fact]
    public void The_default_implementation_does_nothing_not_even_for_null_and_reads_nothing()
    {
        // [SCENARIO] ADR 0047 "In memory it does nothing", "the default implementation is an empty body": a read context
        // that implements only the required members takes any list, null included (only the kernels' contexts refuse it).
        var context = new RequiredMembersOnly();
        IReadContext reads = context;

        reads.Prefetch([Cell("a"), Cell("a"), default, StreamId.For(UnknownCategory, "x")]);
        reads.Prefetch([]);
        reads.Prefetch(null!);

        Assert.Equal(0, context.Calls);
        Assert.Equal(1000, IReadContext.MaxPrefetch);
    }

    [Theory]
    [InlineData(ExecutionMode.Simulate)]
    [InlineData(ExecutionMode.Execute)]
    public void A_hinted_stream_that_is_not_read_is_never_loaded_from_the_state_view(ExecutionMode mode)
    {
        // [SCENARIO] ADR 0047 "What a stream named and never read does. Nothing": over a plain state view (the in-memory
        // one is no prefetching view) the runner loads the cell the handler reads and none of the cells it only names.
        var kernel = Kernel();
        var view = new LoadedStreams(kernel);
        var command = new RunCells(Id(), [Hint("a", "b", "missing", UnknownKey), Get("a")]);

        var outcome = new PlanRunner(kernel.Catalog).Run(Ctx, CommandPlan.Of(command), view, kernel, mode).ToResult(Id(), mode, committed: false);

        Assert.True(outcome.Succeeded, KernelJson.Canonical(outcome.Errors));
        Assert.Contains(Cell("a"), view.Loaded);
        Assert.DoesNotContain(view.Loaded, s => s == Cell("b") || s == Cell("missing") || s.Category == UnknownCategory);
        Assert.Equal([new CellReading("a", 7m, 2, null)], Assert.Single(outcome.Events.Select(e => e.Event).OfType<CellsRead>()).Readings);
    }

    [Fact]
    public void Only_the_reads_are_recorded_in_their_own_order_whatever_the_hint_names_and_in_which_order()
    {
        // [SCENARIO] ADR 0047 "records nothing in the read set ... same reads in the same order": the hint names b before a
        // and a cell that is never read; the recorded reads are the kernel's own, the validator's guard, then a, then b.
        var step = Assert.Single(Kernel().Simulate(Ctx, CommandPlan.Of(new RunCells(Id(), [Hint("unread", "b", "a"), Get("a", "b")]))).Steps);

        Assert.Equal(
            [CompanyArchive.RecordOf(Ctx.Company) + "=False", Cell(Guard) + "=False", Cell("a") + "@2", Cell("b") + "@1"],
            step.Reads.Where(r => r.Stream.Category != "prefetch-toy.report").Select(r => r.ToString()));
    }

    [Fact]
    public async Task Null_is_refused_by_the_kernels_context_in_a_command_and_in_a_committed_read()
    {
        // [SCENARIO] ADR 0047 "Input. null is an ArgumentNullException in the kernels' context, in memory and in PostgreSQL
        // alike": also where the hint has nothing to do.
        var kernel = Kernel();

        var refused = kernel.Simulate(Ctx, CommandPlan.Of(new RunCells(Id(), [new CellOp(CellOpKind.HintNull, [])])));
        Assert.Equal(("prefetch-toy.null-refused", "streams"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Field));

        await Assert.ThrowsAsync<ArgumentNullException>(() => ((ICommittedReads)kernel).ReadCommittedAsync(
            Ctx,
            reads =>
            {
                reads.Prefetch(null!);
                return 0;
            },
            TestContext.Current.CancellationToken));
    }

    /// <summary>A read context with only the members every context must implement; counts their calls.</summary>
    private sealed class RequiredMembersOnly : IReadContext
    {
        public int Calls { get; private set; }

        public CommandContext Context => Ctx;

        public TState? Get<TState>(StreamId stream)
            where TState : class
        {
            Calls++;
            return null;
        }

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class
        {
            Calls++;
            return null;
        }

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class
        {
            Calls++;
            return select(null);
        }

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) =>
            throw new InvalidOperationException("Not used.");
    }

    /// <summary>Records every stream loaded from the view.</summary>
    private sealed class LoadedStreams(IStateView inner) : IStateView
    {
        public HashSet<StreamId> Loaded { get; } = [];

        public StreamSnapshot Load(StreamId stream)
        {
            Loaded.Add(stream);
            return inner.Load(stream);
        }

        public StreamSnapshot LoadVersion(StreamId record, long version) => inner.LoadVersion(record, version);
    }
}
