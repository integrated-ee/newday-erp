using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// #786: <see cref="StockPostings.Prefetch"/> "names, ahead of reading them, what a posting of these lines reads whatever it
/// decides: each item, location and stock stream, and the period calendar". It reads nothing, leaves out lines whose codes
/// are not valid, and names at most the first 500 items and locations.
/// </summary>
public sealed class StockPrefetchTests
{
    /// <summary>Records what is named; every read fails.</summary>
    private sealed class NamesOnly : IReadContext
    {
        public List<StreamId> Named { get; } = [];

        public CommandContext Context => TestContexts.Default;

        public void Prefetch(IReadOnlyCollection<StreamId> streams)
        {
            ArgumentNullException.ThrowIfNull(streams);
            Assert.True(streams.Count <= IReadContext.MaxPrefetch, $"One call names {streams.Count} streams; those beyond {IReadContext.MaxPrefetch} are ignored.");
            Named.AddRange(streams);
        }

        public TState? Get<TState>(StreamId stream)
            where TState : class => throw new InvalidOperationException("The hint must not read " + stream);

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class => throw new InvalidOperationException("The hint must not read " + record);

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class => throw new InvalidOperationException("The hint must not read " + stream);

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) =>
            throw new InvalidOperationException("The hint must not ask a provider.");
    }

    private static string[] Expected(params (string Item, string Location)[] refs) =>
    [
        .. refs.SelectMany(r => new[] { InventoryStreams.Item(Company, r.Item), InventoryStreams.Location(Company, r.Location), InventoryStreams.Stock(Company, r.Item, r.Location) })
            .Append(Periods.Calendar(Company)).Select(s => s.ToString()).Distinct().Order(StringComparer.Ordinal),
    ];

    private static string[] NamedFor(IEnumerable<StockRef> lines)
    {
        var reads = new NamesOnly();
        StockPostings.Prefetch(lines, reads);
        return [.. reads.Named.Select(s => s.ToString()).Distinct().Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void It_names_items_locations_stock_streams_and_the_calendar_and_reads_nothing()
    {
        // [SCENARIO] #786, repeats allowed.
        Assert.Equal(
            Expected((F, Shop), (F, Main), (W, Main)),
            NamedFor([new StockRef(F, Shop), new StockRef(F, Main), new StockRef(W, Main), new StockRef(F, Shop)]));
    }

    [Fact]
    public void Lines_without_valid_codes_are_left_out_and_the_others_still_named()
    {
        // [SCENARIO] "A line that is no valid item and location code is left out: the posting refuses it": no exception.
        Assert.Equal(
            Expected((F, Shop)),
            NamedFor([new StockRef("", Shop), new StockRef(F, ""), new StockRef(null!, null!), new StockRef(F, Shop)]));
    }

    [Theory]
    [InlineData(500, 500)]
    [InlineData(501, 500)]
    [InlineData(2000, 500)]
    public void At_most_the_first_500_items_and_locations_are_named(int lines, int named)
    {
        // [SCENARIO] "at most the first 500 items and locations (three streams each)".
        var refs = Enumerable.Range(1, lines).Select(i => (Item: FormattableString.Invariant($"I{i:D5}"), Location: Main)).ToArray();

        var streams = NamedFor(refs.Select(r => new StockRef(r.Item, r.Location)));

        Assert.Equal(Expected([.. refs.Take(named)]), streams);
    }
}
