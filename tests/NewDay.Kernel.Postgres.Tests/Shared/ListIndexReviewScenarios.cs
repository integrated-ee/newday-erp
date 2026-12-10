using System.Text;
using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Review M1 on PR #271 (docs/specs/paged-read-models.md L5, L8, L9), on both kernels: a name is cut at 100 UTF-16
/// units for its sort key, and a character above U+FFFF there must not be cut in half. Half a character has no UTF-8:
/// PostgreSQL could not store the entry (a 500 at commit although simulate succeeded) and the cursor could not be
/// encoded. Keys made by <see cref="ListKeys"/> are whole characters; an entry with a lone surrogate from anywhere else
/// is refused <c>kernel.invalid-index-key</c> on simulate and execute alike.
/// </summary>
public abstract class ListIndexReviewScenarios(IKernelFactory factory, PropertyBudget budget)
{
    private const string Emoji = "\U0001F600"; // one character, two UTF-16 units, four UTF-8 bytes

    private static IStateStore Store(IKernelUnderTest kernel) => kernel switch
    {
        InMemoryUnderTest memory => memory.Inner,
        PostgresUnderTest postgres => postgres.Inner,
        _ => throw new InvalidOperationException("Unknown kernel under test: " + kernel.GetType().Name),
    };

    /// <summary>A name with characters above U+FFFF around position 100 (a state with a lone surrogate has no JSON PostgreSQL stores).</summary>
    private static readonly Gen<string> NameGen =
        Gen.Select(Gen.Int[94, 102], Gen.OneOf(new[] { Emoji, Emoji + Emoji, "x" + Emoji, Emoji + "x" + Emoji }), Gen.Int[0, 4], Gen.Char['a', 'z'], (before, odd, after, letter) =>
            new string(letter, before) + odd + new string('b', after));

    private static readonly Gen<SaveTextItem[]> CaseGen =
        Gen.Select(Gen.Int[0, 3], NameGen, (key, name) => new SaveTextItem(Guid.NewGuid(), "k" + key, name)).Array[1, 6];

    private static async Task<string> PagesAsync(IStateStore store)
    {
        var text = new StringBuilder();
        var company = ListKeys.Company(Ctx.Company);
        foreach (var (index, partition) in new[] { (TextListModule.ByName, company), (TextListModule.Lookup, company), (TextListModule.Lookup, ListKeys.WordsPartition(company)) })
        {
            foreach (var descending in new[] { false, true })
            {
                var rows = await ListIndexScenarios.AllAsync(store, index, partition, 2, descending);
                foreach (var row in rows)
                {
                    // Every key is whole characters within 100 units, and its cursor survives the round trip.
                    Assert.False(ListKeys.HasLoneSurrogate(row.SortKey), "A sort key holds half a character: " + Escape(row.SortKey));
                    Assert.True(row.SortKey.Length <= ListKeys.MaxText, "A sort key is longer than ListKeys.MaxText.");
                    Assert.Equal(row.Cursor, ListIndexCursor.Decode(row.Cursor.Encode()));
                }

                text.Append(index).Append('/').Append(partition).Append(descending ? " desc: " : " asc: ")
                    .AppendLine(Canon.Json(rows.Select(r => new { SortKey = Escape(r.SortKey), r.Row.Stream.Key, r.Row.Version })));
            }
        }

        return text.ToString();
    }

    private static string Escape(string text) => string.Concat(text.Select(c => c < 0x7F ? c.ToString() : $"\\u{(int)c:X4}"));

    [Fact]
    public Task M1_names_with_characters_above_U_FFFF_at_the_cut_commit_and_page_alike_on_both_kernels() =>
        Check.SampleAsync(CaseGen, async saves =>
        {
            // [SCENARIO] Review M1: whatever the name holds around position 100 (a four-byte character the cut would split,
            // or two of them), the save commits, simulate and execute agree, the keys are whole
            // characters, and the kernel pages exactly like the in-memory reference kernel.
            await using var kernel = await factory.StartAsync(new TextListModule());
            var reference = new InMemoryKernel(new TextListModule());
            foreach (var save in saves)
            {
                var simulated = await kernel.SimulateAsync(save);
                var executed = await kernel.ExecuteAsync(save);
                Assert.True(executed.Committed && executed.Succeeded, Canon.Json(executed.Errors));
                Assert.Equal(Canon.Steps(simulated), Canon.Steps(executed));
                Assert.True(reference.Execute(Ctx, CommandPlan.Of(save)).Committed);
            }

            Assert.Equal(await PagesAsync(reference), await PagesAsync(Store(kernel)));
        }, iter: budget.Iterations, threads: budget.Threads);

    [Fact]
    public async Task M1_the_word_lookup_finds_a_name_whose_cut_falls_inside_a_character()
    {
        // [SCENARIO] Review M1 with L24: the search text is cut like the keys, so a long search that ends in the middle
        // of a four-byte character still finds the option, on both kernels.
        await using var kernel = await factory.StartAsync(new TextListModule());
        var name = new string('a', 99) + Emoji + "tail";
        await kernel.GivenAsync(new SaveTextItem(Guid.NewGuid(), "k1", name));
        var surface = new InMemoryKernel(new TextListModule());
        var scope = new ReadScope(Ctx.Tenant, Ctx.Company, Store(kernel), surface, surface.Explainer());

        var options = await scope.LookupAsync(TextListModule.Lookup, name, 10, r => TextListModule.Option(r.Stream, (TextItem)r.State), r => ListKeys.Text(((TextItem)r.State).Name), Ct);
        var tail = await scope.LookupAsync(TextListModule.Lookup, "TAIL", 10, r => TextListModule.Option(r.Stream, (TextItem)r.State), r => ListKeys.Text(((TextItem)r.State).Name), Ct);

        Assert.Equal(["k1"], options.Select(o => o.Id));
        Assert.Equal(["k1"], tail.Select(o => o.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task M1_an_entry_with_a_lone_surrogate_is_refused_on_simulate_and_execute_and_the_plan_writes_nothing(int @case)
    {
        // [SCENARIO] Review M1 with L8: an entry a module builds without ListKeys can hold half a character; it is
        // refused kernel.invalid-index-key like a NUL, in simulate and execute, instead of failing PostgreSQL's commit.
        // (The strings are built here: xUnit's test case serialization would replace a lone surrogate in InlineData.)
        var (partition, sortKey) = @case switch
        {
            0 => ("p" + (char)0xD800, "k"),
            1 => ("p", "k" + (char)0xDC00),
            _ => ("p", (char)0xD83D + "k"),
        };
        await using var kernel = await factory.StartAsync(ToyListModule.WithToys());
        Command[] plan = [new SaveRawListed(Guid.NewGuid(), "ok", "p", "fine", false), new SaveRawListed(Guid.NewGuid(), "bad", partition, sortKey, false)];
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.SimulateAsync(plan);
        var executed = await kernel.ExecuteAsync(plan);

        foreach (var result in new[] { simulated, executed })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Steps[1].Errors);
            Assert.Equal((KernelErrorCodes.InvalidIndexKey, "index-key-valid"), (error.Code, error.Rule));
        }

        Assert.Equal(Canon.Steps(simulated), Canon.Steps(executed));
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Empty(await Store(kernel).ListIndexAsync(Ctx.Tenant, new ListIndexRead(ToyListModule.Raw, "p", 10), Ct));
    }
}

public sealed class InMemoryListIndexReviewScenarios()
    : ListIndexReviewScenarios(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 200, MaxLength: 6, Threads: Environment.ProcessorCount));

/// <summary>Every sample gets its own database, so the budget is small.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresListIndexReviewScenarios(PostgresServer server)
    : ListIndexReviewScenarios(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 12, MaxLength: 6, Threads: 1));
