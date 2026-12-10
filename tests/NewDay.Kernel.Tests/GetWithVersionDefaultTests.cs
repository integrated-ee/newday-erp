using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// #640 4: <see cref="IReadContext.GetWithVersion{TState}"/> has a default implementation for read contexts that know no
/// stream versions (test doubles, partner contexts). It must throw <see cref="NotSupportedException"/>, never fall back to
/// <see cref="IReadContext.Get{TState}"/> with a made-up version: a version 0 would pass a handler's "still current" check.
/// </summary>
public sealed class GetWithVersionDefaultTests
{
    [Fact]
    public void The_default_implementation_throws_NotSupportedException_without_reading()
    {
        // [SCENARIO] #640 4: a read context implementing only the required members throws NotSupportedException from
        // GetWithVersion, and does not read the stream through Get (which would answer a state with no version).
        var context = new GetOnlyReadContext();

        var failure = Assert.Throws<NotSupportedException>(() => ((IReadContext)context).GetWithVersion<ToyAccount>(ToyModule.Account("A")));

        Assert.Equal("This read context reads no stream versions.", failure.Message);
        Assert.Equal(0, context.Gets);
    }

    /// <summary>A read context with only the members every context must implement; it has an account A.</summary>
    private sealed class GetOnlyReadContext : IReadContext
    {
        public int Gets { get; private set; }

        public CommandContext Context => TestContexts.Default;

        public TState? Get<TState>(StreamId stream)
            where TState : class
        {
            Gets++;
            return new ToyAccount("A", "Alice", 1m) as TState;
        }

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class => throw new InvalidOperationException("Not used.");

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class => throw new InvalidOperationException("Not used.");

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) =>
            throw new InvalidOperationException("Not used.");
    }
}
