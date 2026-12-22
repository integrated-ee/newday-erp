using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// #407, the default implementations of the two reads <c>attachment.add</c> uses, for read contexts that implement only
/// the required members (test doubles, wrappers), as <see cref="GetWithVersionDefaultTests"/> does for #640.
/// <see cref="IReadContext.TakesAttachments"/> asks the catalog, which such a context does not have: it throws
/// <see cref="NotSupportedException"/> and never answers "no" it does not know. <see cref="IReadContext.Exists"/>
/// needs no catalog: it reads through the context's own <see cref="IReadContext.Use{TState, TValue}"/>, so the context
/// records the read as it records any value read.
/// </summary>
public sealed class ExistsAndTakesAttachmentsDefaultTests
{
    [Fact]
    public void The_default_TakesAttachments_throws_NotSupportedException_without_reading()
    {
        // [SCENARIO] #407: a read context implementing only the required members throws NotSupportedException from
        // TakesAttachments, without a Get or Use.
        var context = new UseOnlyReadContext();

        var failure = Assert.Throws<NotSupportedException>(() => ((IReadContext)context).TakesAttachments("toy.account"));

        Assert.Equal("This read context knows no record reads.", failure.Message);
        Assert.Equal((0, 0), (context.Gets, context.Uses.Count));
    }

    [Fact]
    public void The_default_Exists_reads_through_Use_and_answers_whether_the_stream_has_state()
    {
        // [SCENARIO] #407: account A has state, account B none. The default Exists makes one Use per call, of that
        // stream, and answers whether the state is there; it never calls Get.
        var context = new UseOnlyReadContext();
        IReadContext reads = context;

        Assert.True(reads.Exists(ToyModule.Account("A")));
        Assert.False(reads.Exists(ToyModule.Account("B")));

        Assert.Equal([ToyModule.Account("A"), ToyModule.Account("B")], context.Uses);
        Assert.Equal(0, context.Gets);
    }

    /// <summary>A read context with only the members every context must implement; it has account A and nothing else.</summary>
    private sealed class UseOnlyReadContext : IReadContext
    {
        public int Gets { get; private set; }

        public List<StreamId> Uses { get; } = [];

        public CommandContext Context => TestContexts.Default;

        public TState? Get<TState>(StreamId stream)
            where TState : class
        {
            Gets++;
            return StateOf(stream) as TState;
        }

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class => throw new InvalidOperationException("Not used.");

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class
        {
            Uses.Add(stream);
            return select(StateOf(stream) as TState);
        }

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) =>
            throw new InvalidOperationException("Not used.");

        private static ToyAccount? StateOf(StreamId stream) =>
            stream == ToyModule.Account("A") ? new ToyAccount("A", "Alice", 1m) : null;
    }
}
