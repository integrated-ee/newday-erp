using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/paged-read-models.md L6, L7 and L9 under random saves, renames, partition moves, closes, hides and
/// refusals: paging through every partition with any limit, in both directions, returns exactly the committed states'
/// entries once each, in order; the rebuilt kernel reads the same; and the kernel under test reads exactly what the
/// in-memory reference kernel reads for the same commands.
/// </summary>
public abstract class ListIndexPropertyTests(IKernelFactory factory, PropertyBudget budget)
{
    private static readonly string[] Keys = ["k0", "k1", "k2", "k3", "k4", "k5"];
    private static readonly string[] Names = ["a", "A", "b", "Bb", "same", "ä", "z", " "];
    private static readonly string[] Groups = ["g", "h"];
    private static readonly string[] Partitions = ["all", ToyListModule.Group("g"), ToyListModule.Group("h")];
    private static readonly string[] Indexes = [ToyListModule.ByName, ToyListModule.OpenByDue];

    private static readonly Gen<ListedItemInput> ItemGen =
        Gen.Select(Gen.OneOf(Keys), Gen.OneOf(Names), Gen.OneOf(Groups), Gen.Bool, Gen.Int[1, 4], Gen.Int[0, 9], (key, name, group, open, day, hide) =>
            new ListedItemInput(key, name, group, open, new DateOnly(2026, 11, day), hide == 0));

    private static readonly Gen<Command> SaveGen = ItemGen.Array[1, 3].Select(items => (Command)new SaveListedItems(Guid.NewGuid(), items));

    private Gen<(Command[] Commands, int Limit, bool Descending)> CaseGen =>
        Gen.Select(SaveGen.Array[1, budget.MaxLength], Gen.Int[1, 5], Gen.Bool, (commands, limit, descending) => (commands, limit, descending));

    private static async Task<string> PagesAsync(IStateStore store, int limit, bool descending)
    {
        var text = new List<string>();
        foreach (var index in Indexes)
        {
            foreach (var partition in Partitions)
            {
                var rows = await ListIndexScenarios.AllAsync(store, index, partition, limit, descending);
                text.Add($"{index}/{partition}: {Canon.Json(rows.Select(r => new { r.SortKey, Key = r.Row.Stream.Key, r.Row.Version, r.Row.State }))}");
            }
        }

        return string.Join('\n', text);
    }

    /// <summary>The pages the spec says: every committed item's entries, sorted by sort key then stream key.</summary>
    private static string ExpectedPages(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, bool descending)
    {
        var items = streams.Where(s => s.Key.Category == ToyListModule.Category && s.Value.State is ListedItem).ToArray();
        var text = new List<string>();
        foreach (var index in Indexes)
        {
            foreach (var partition in Partitions)
            {
                var rows = items
                    .SelectMany(s =>
                    {
                        var item = (ListedItem)s.Value.State!;
                        var entries = index == ToyListModule.ByName ? ToyListModule.ByNameEntries(item) : ToyListModule.OpenEntries(item);
                        return entries.Where(e => e.Partition == partition).Select(e => new { e.SortKey, Key = s.Key.Key, s.Value.Version, State = (object)item });
                    })
                    .OrderBy(r => r.SortKey, StringComparer.Ordinal)
                    .ThenBy(r => r.Key, StringComparer.Ordinal)
                    .ToList();
                if (descending)
                {
                    rows.Reverse();
                }

                text.Add($"{index}/{partition}: {Canon.Json(rows)}");
            }
        }

        return string.Join('\n', text);
    }

    private static IStateStore Store(IKernelUnderTest kernel) => kernel switch
    {
        InMemoryUnderTest memory => memory.Inner,
        PostgresUnderTest postgres => postgres.Inner,
        _ => throw new InvalidOperationException(),
    };

    [Fact]
    public Task L6_L7_L9_paging_returns_every_entry_once_in_order_rebuilds_identically_and_matches_the_reference_kernel() =>
        Check.SampleAsync(CaseGen, async sample =>
        {
            // [SCENARIO] L6, L7, L9: whatever was saved, renamed, moved, closed or hidden (and whatever was refused),
            // Show more through any partition yields the committed entries exactly once in order; a rebuild reads the
            // same; and the PostgreSQL kernel pages exactly like the in-memory kernel, cursors included.
            await using var kernel = await factory.StartAsync(ToyListModule.WithToys());
            var reference = new InMemoryKernel(ToyListModule.WithToys());
            foreach (var command in sample.Commands)
            {
                var result = await kernel.ExecuteAsync(command);
                var expected = reference.Execute(Ctx, CommandPlan.Of(command));
                Assert.Equal(expected.Committed, result.Committed);
            }

            var pages = await PagesAsync(Store(kernel), sample.Limit, sample.Descending);

            Assert.Equal(ExpectedPages(await kernel.StreamsAsync(), sample.Descending), pages);
            Assert.Equal(await PagesAsync(reference, sample.Limit, sample.Descending), pages);

            IStateStore rebuilt = kernel switch
            {
                InMemoryUnderTest memory => memory.Inner.Replay(),
                PostgresUnderTest postgres => await RebuiltAsync(postgres),
                _ => throw new InvalidOperationException(),
            };
            Assert.Equal(pages, await PagesAsync(rebuilt, sample.Limit, sample.Descending));
        }, iter: budget.Iterations, threads: budget.Threads);

    private static async Task<IStateStore> RebuiltAsync(PostgresUnderTest postgres)
    {
        await postgres.Inner.RebuildProjectionsAsync(Ct);
        return postgres.Inner;
    }
}

public sealed class InMemoryListIndexPropertyTests()
    : ListIndexPropertyTests(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 150, MaxLength: 15, Threads: Environment.ProcessorCount));

/// <summary>Every sample gets its own database, so the budget is small.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresListIndexPropertyTests(PostgresServer server)
    : ListIndexPropertyTests(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 6, MaxLength: 10, Threads: 1));
