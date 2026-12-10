using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/paged-read-models.md section 1 (#256): the kernel's list index, on both kernels. A list reads one
/// bounded page of a sorted partition instead of every state of a category; the entries are written in the commit,
/// move with their state, are rebuilt with the states and never written by a simulation. A wrong order, a stale entry
/// or a duplicate here is a list on screen that skips, repeats or misplaces a document.
/// </summary>
public abstract class ListIndexScenarios(IKernelFactory factory)
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static Guid Id() => Guid.NewGuid();

    private static IStateStore Store(IKernelUnderTest kernel) => kernel switch
    {
        InMemoryUnderTest memory => memory.Inner,
        PostgresUnderTest postgres => postgres.Inner,
        _ => throw new InvalidOperationException("Unknown kernel under test: " + kernel.GetType().Name),
    };

    private Task<IKernelUnderTest> StartAsync() => factory.StartAsync(ToyListModule.WithToys());

    private static SaveListedItems Save(params ListedItemInput[] items) => new(Id(), items);

    private static ListedItemInput Item(string key, string name, string group = "g", bool open = true, int dueDay = 1, bool hidden = false) =>
        new(key, name, group, open, Nov1.AddDays(dueDay - 1), hidden);

    private static ListedItem State(ListedItemInput input) => new(input.Name, input.Group, input.Open, input.Due, input.Hidden);

    private static Task<IReadOnlyList<ListIndexRow>> PageAsync(IKernelUnderTest kernel, ListIndexRead read) =>
        Store(kernel).ListIndexAsync(Ctx.Tenant, read, Ct);

    private static Task<IReadOnlyList<ListIndexRow>> PageAsync(IKernelUnderTest kernel, string index, string partition, int limit = 100) =>
        PageAsync(kernel, new ListIndexRead(index, partition, limit));

    /// <summary>Every row of a partition, page by page with the last row's cursor.</summary>
    internal static async Task<List<ListIndexRow>> AllAsync(IStateStore store, string index, string partition, int limit, bool descending = false, string? prefix = null)
    {
        var rows = new List<ListIndexRow>();
        ListIndexCursor? after = null;
        for (var guard = 0; guard < 100_000; guard++)
        {
            var page = await store.ListIndexAsync(Ctx.Tenant, new ListIndexRead(index, partition, limit) { After = after, Descending = descending, Prefix = prefix }, Ct);
            Assert.True(page.Count <= limit, $"A page of limit {limit} returned {page.Count} rows.");
            rows.AddRange(page);
            if (page.Count < limit)
            {
                return rows;
            }

            after = page[^1].Cursor;
        }

        throw new InvalidOperationException("The partition did not end.");
    }

    private static (string SortKey, string Key)[] Keys(IEnumerable<ListIndexRow> rows) => [.. rows.Select(r => (r.SortKey, r.Row.Stream.Key))];

    // ---- L2: written in the commit, never by a simulation ------------------------------------------

    [Fact]
    public async Task L2_a_committed_save_is_listed_in_each_of_its_partitions_with_its_version_and_state()
    {
        // [SCENARIO] L2: a record opened in a list right after it was saved must be there (read your writes), with the
        // version and state the record read shows; it is in the partitions its entries name and in no other.
        await using var kernel = await StartAsync();
        var beta = Item("k1", "Beta", group: "g1");

        await kernel.GivenAsync(Save(beta));

        var expected = new ListIndexRow("BETA", new StateRow(ToyListModule.Item("k1"), 1, State(beta)));
        Assert.Equal([expected], await PageAsync(kernel, ToyListModule.ByName, "all"));
        Assert.Equal([expected], await PageAsync(kernel, ToyListModule.ByName, ToyListModule.Group("g1")));
        Assert.Empty(await PageAsync(kernel, ToyListModule.ByName, ToyListModule.Group("g2")));
        Assert.Equal(["2026-11-01"], (await PageAsync(kernel, ToyListModule.OpenByDue, "all")).Select(r => r.SortKey));
    }

    [Fact]
    public async Task L2_a_simulation_and_a_refused_plan_list_nothing()
    {
        // [SCENARIO] L2 and design rule 3: simulate runs the commit path without committing, so it must not leave an
        // entry behind; a plan whose second step is refused commits nothing, its first step's entries included.
        await using var kernel = await StartAsync();

        var simulated = await kernel.SimulateAsync(Save(Item("k1", "Beta")));
        var refused = await kernel.ExecuteAsync(Save(Item("k2", "Gamma")), Save(Item("k3", " ")));

        Assert.True(simulated.Succeeded, "The simulation itself succeeds.");
        Assert.False(refused.Committed);
        Assert.Empty(await PageAsync(kernel, ToyListModule.ByName, "all"));
        Assert.Empty(await PageAsync(kernel, ToyListModule.OpenByDue, "all"));
    }

    // ---- L3: entries move with their state -----------------------------------------------------------

    [Fact]
    public async Task L3_a_rename_moves_the_entry_and_leaves_no_stale_one()
    {
        // [SCENARIO] L3: a customer renamed from "Zeta" to "Alpha" moves from the end of the list to the start; the
        // old entry must go in the same commit, or the list shows the customer twice.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Save(Item("k1", "Zeta")), Save(Item("k2", "Mid")));

        await kernel.GivenAsync(Save(Item("k1", "Alpha")));

        var rows = await PageAsync(kernel, ToyListModule.ByName, "all");
        Assert.Equal([("ALPHA", "k1"), ("MID", "k2")], Keys(rows));
        Assert.Equal(2, rows[0].Row.Version);
        Assert.Empty(await PageAsync(kernel, new ListIndexRead(ToyListModule.ByName, "all", 10) { Prefix = "ZETA" }));
    }

    [Fact]
    public async Task L3_a_partition_change_moves_the_entry_to_the_new_partition_only()
    {
        // [SCENARIO] L3: an invoice moved to another customer must leave the first customer's list.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Save(Item("k1", "Beta", group: "g1")));

        await kernel.GivenAsync(Save(Item("k1", "Beta", group: "g2")));

        Assert.Empty(await PageAsync(kernel, ToyListModule.ByName, ToyListModule.Group("g1")));
        Assert.Equal([("BETA", "k1")], Keys(await PageAsync(kernel, ToyListModule.ByName, ToyListModule.Group("g2"))));
    }

    [Fact]
    public async Task L3_a_state_with_no_entries_leaves_the_index_and_comes_back_when_it_lists_again()
    {
        // [SCENARIO] L3 and #251: a settled item leaves the open items; unapplied, it is back with its new version.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Save(Item("k1", "Beta", open: true, dueDay: 5)), Save(Item("k2", "Gamma", open: true, dueDay: 3)));

        await kernel.GivenAsync(Save(Item("k1", "Beta", open: false, dueDay: 5)));
        Assert.Equal([("2026-11-03", "k2")], Keys(await PageAsync(kernel, ToyListModule.OpenByDue, "all")));

        await kernel.GivenAsync(Save(Item("k1", "Beta", open: true, dueDay: 5)));
        var rows = await PageAsync(kernel, ToyListModule.OpenByDue, "all");
        Assert.Equal([("2026-11-03", "k2"), ("2026-11-05", "k1")], Keys(rows));
        Assert.Equal(3, rows[1].Row.Version);

        await kernel.GivenAsync(Save(Item("k2", "Gamma", hidden: true)));
        Assert.DoesNotContain("k2", (await PageAsync(kernel, ToyListModule.ByName, "all")).Select(r => r.Row.Stream.Key));
        Assert.DoesNotContain("k2", (await PageAsync(kernel, ToyListModule.ByName, ToyListModule.Group("g"))).Select(r => r.Row.Stream.Key));
    }

    // ---- L4: order, direction, cursor, prefix, partitions ---------------------------------------------

    /// <summary>Names whose ordinal, culture and case orders differ, two equal names, and a look-alike partition.</summary>
    private static readonly ListedItemInput[] Mixed =
    [
        Item("k5", "b"), Item("k1", "a10"), Item("k2", "a2"), Item("k3", "A1"), Item("k4", "Émile"),
        Item("k9", "same"), Item("k8", "same"), Item("k7", "Zed", group: "g2"), Item("k6", "a3", group: "g2"),
    ];

    private static (string SortKey, string Key)[] Expected(IEnumerable<ListedItemInput> items, string partition) =>
        [.. items
            .SelectMany(i => ToyListModule.ByNameEntries(State(i)).Where(e => e.Partition == partition).Select(e => (e.SortKey, i.Key)))
            .OrderBy(e => e.SortKey, StringComparer.Ordinal)
            .ThenBy(e => e.Key, StringComparer.Ordinal)];

    [Fact]
    public async Task L4_ascending_is_ordinal_by_sort_key_then_stream_key_and_partitions_never_mix()
    {
        // [SCENARIO] L4: A1 < A10 < A2 < A3 < B < SAME(k8) < SAME(k9) < ZED < ÉMILE (ordinal: É is above Z). Equal
        // sort keys are told apart by stream key, so neither hides the other and a cursor can stop between them.
        // Partition "group:g" must not include "group:g2" (a prefix look-alike).
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Save(Mixed));

        var all = await PageAsync(kernel, ToyListModule.ByName, "all");
        var g = await PageAsync(kernel, ToyListModule.ByName, ToyListModule.Group("g"));

        Assert.Equal(Expected(Mixed, "all"), Keys(all));
        Assert.Equal(["A1", "A10", "A2", "A3", "B", "SAME", "SAME", "ZED", "ÉMILE"], all.Select(r => r.SortKey));
        Assert.Equal(["k8", "k9"], all.Where(r => r.SortKey == "SAME").Select(r => r.Row.Stream.Key));
        Assert.Equal(Expected(Mixed, ToyListModule.Group("g")), Keys(g));
        Assert.DoesNotContain(g, r => r.Row.Stream.Key is "k6" or "k7");
    }

    [Fact]
    public async Task L4_descending_is_the_exact_reverse()
    {
        // [SCENARIO] L4: documents are newest first; the reverse must reverse the stream-key tie-break too (k9 before
        // k8), or a descending cursor that stops between equal keys skips or repeats a row.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Save(Mixed));

        var rows = await PageAsync(kernel, new ListIndexRead(ToyListModule.ByName, "all", 100) { Descending = true });

        Assert.Equal(Expected(Mixed, "all").Reverse().ToArray(), Keys(rows));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(4, false)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    public async Task L4_pages_with_the_last_rows_cursor_follow_each_other_without_gap_or_repeat(int limit, bool descending)
    {
        // [SCENARIO] L4: Show more reads after the cursor; with limit 1 the cursor stops between the two "SAME" rows.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Save(Mixed));
        var expected = Expected(Mixed, "all");

        var rows = await AllAsync(Store(kernel), ToyListModule.ByName, "all", limit, descending);

        Assert.Equal(descending ? expected.Reverse().ToArray() : expected, Keys(rows));
    }

    [Fact]
    public async Task L4_a_prefix_keeps_only_sort_keys_starting_with_it_ordinally_in_both_directions()
    {
        // [SCENARIO] L4 and L24: a lookup searches by prefix through the index. "A" matches A1, A10, A2, A3 (case is
        // the module's choice: these keys are upper-cased, so "a" matches nothing); with a cursor the prefix still holds.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Save(Mixed));

        var up = await PageAsync(kernel, new ListIndexRead(ToyListModule.ByName, "all", 100) { Prefix = "A" });
        var down = await AllAsync(Store(kernel), ToyListModule.ByName, "all", 1, descending: true, prefix: "A");

        Assert.Equal(["A1", "A10", "A2", "A3"], up.Select(r => r.SortKey));
        Assert.Equal(["A3", "A2", "A10", "A1"], down.Select(r => r.SortKey));
        Assert.Empty(await PageAsync(kernel, new ListIndexRead(ToyListModule.ByName, "all", 100) { Prefix = "a" }));
        Assert.Equal(["A10"], (await PageAsync(kernel, new ListIndexRead(ToyListModule.ByName, "all", 100) { Prefix = "A1", After = up[0].Cursor })).Select(r => r.SortKey));
    }

    [Fact]
    public async Task L4_a_limit_below_one_and_an_unknown_index_are_refused()
    {
        await using var kernel = await StartAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => PageAsync(kernel, ToyListModule.ByName, "all", limit: 0));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PageAsync(kernel, "toy-list.nowhere", "all"));
    }

    // ---- L1: any kind of category ---------------------------------------------------------------------

    [Fact]
    public async Task L1_an_event_sourced_projection_and_a_keyed_sync_projection_of_other_modules_are_indexed_too()
    {
        // [SCENARIO] L1: documents are event streams (sales invoices), open items too; credit-used style rows are keyed
        // sync projections. The index follows each folded state: credit used moves as invoices fold into it.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(
            ToyInvoiceSeries(),
            new OpenAccount(Id(), "A", "Zoe"),
            new OpenAccount(Id(), "B", "adam"),
            new IssueInvoice(Id(), "A", 50m),
            new IssueInvoice(Id(), "B", 30m),
            new IssueInvoice(Id(), "B", 40m));

        var accounts = await PageAsync(kernel, ToyListModule.AccountsByHolder, "all");
        var credit = await PageAsync(kernel, ToyListModule.CreditByUsed, "all");

        Assert.Equal([("ADAM", "B"), ("ZOE", "A")], Keys(accounts));
        Assert.Equal("adam", Assert.IsType<ToyAccount>(accounts[0].Row.State).Name);
        Assert.Equal([(ToyListModule.UsedKey(50m), "A"), (ToyListModule.UsedKey(70m), "B")], Keys(credit));
        Assert.Equal(2, credit[1].Row.Version);
    }

    // ---- L7: rebuild = state --------------------------------------------------------------------------

    [Fact]
    public async Task L7_a_rebuild_gives_identical_pages()
    {
        // [SCENARIO] L7: after a fold change the deployment rebuilds projections; the lists must come back exactly.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Save(Mixed), Save(Item("k1", "Omega", open: false)), Save(Item("k5", "b", hidden: true)), ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Zoe"));
        string[] indexes = [ToyListModule.ByName, ToyListModule.OpenByDue, ToyListModule.AccountsByHolder];
        string[] partitions = ["all", ToyListModule.Group("g"), ToyListModule.Group("g2")];

        async Task<string> ReadAllAsync(IStateStore store)
        {
            var text = new List<string>();
            foreach (var index in indexes)
            {
                foreach (var partition in partitions)
                {
                    text.Add(index + "/" + partition + ": " + Canon.Json(await AllAsync(store, index, partition, 2)));
                }
            }

            return string.Join('\n', text);
        }

        var live = await ReadAllAsync(Store(kernel));
        IStateStore rebuilt;
        switch (kernel)
        {
            case InMemoryUnderTest memory:
                rebuilt = memory.Inner.Replay();
                break;
            case PostgresUnderTest postgres:
                await postgres.Inner.RebuildProjectionsAsync(Ct);
                rebuilt = postgres.Inner;
                break;
            default:
                throw new InvalidOperationException();
        }

        Assert.Contains("OMEGA", live, StringComparison.Ordinal);
        Assert.Equal(live, await ReadAllAsync(rebuilt));
    }

    // ---- L8: invalid entries ----------------------------------------------------------------------------

    [Theory]
    [InlineData("", "k", false)]
    [InlineData("p", "", false)]
    [InlineData("p\0q", "k", false)]
    [InlineData("p", "k\0", false)]
    [InlineData("p", "k", true)]
    public async Task L8_an_invalid_entry_is_refused_on_simulate_and_execute_and_the_plan_writes_nothing(string partition, string sortKey, bool twice)
    {
        // [SCENARIO] L8: an entry built from another module's data (an empty number, a NUL from an import) must not crash
        // the commit or be stored half: the step is refused kernel.invalid-index-key, and the plan's valid first step is
        // not listed either.
        await using var kernel = await StartAsync();
        Command[] plan = [new SaveRawListed(Id(), "ok", "p", "fine", false), new SaveRawListed(Id(), "bad", partition, sortKey, twice)];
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
        Assert.Empty(await PageAsync(kernel, ToyListModule.Raw, "p"));
    }

    // ---- L10: scale -------------------------------------------------------------------------------------

    [Fact]
    public async Task L10_twenty_thousand_rows_page_from_the_start_the_middle_and_the_end()
    {
        // [SCENARIO] L10: 20 000 rows in one partition (four times the old 5000 cap). The first page, the page after
        // row 10 000 and the last page (descending) are exactly the right 100 rows; each read returns 100 rows.
        await using var kernel = await StartAsync();
        const int Total = 20_000;
        for (var batch = 0; batch < Total / 1000; batch++)
        {
            await kernel.GivenAsync(Save([.. Enumerable.Range(batch * 1000, 1000).Select(i => Item(Key(i), Name(i), open: false))]));
        }

        var first = await PageAsync(kernel, ToyListModule.ByName, "all");
        var middle = await PageAsync(kernel, new ListIndexRead(ToyListModule.ByName, "all", 100) { After = new ListIndexCursor(Name(9_999).ToUpperInvariant(), Key(9_999)) });
        var last = await PageAsync(kernel, new ListIndexRead(ToyListModule.ByName, "all", 100) { Descending = true });

        Assert.Equal(Enumerable.Range(0, 100).Select(Key), first.Select(r => r.Row.Stream.Key));
        Assert.Equal(Enumerable.Range(10_000, 100).Select(Key), middle.Select(r => r.Row.Stream.Key));
        Assert.Equal(Enumerable.Range(Total - 100, 100).Reverse().Select(Key), last.Select(r => r.Row.Stream.Key));
        Assert.Equal(new ListedItem(Name(19_999), "g", false, Nov1, false), last[0].Row.State);

        static string Key(int i) => FormattableString.Invariant($"i{i:D5}");
        static string Name(int i) => FormattableString.Invariant($"n{i:D5}");
    }

    // ---- L11: concurrency ----------------------------------------------------------------------------------

    [Fact]
    public async Task L11_two_commands_listing_different_states_in_one_partition_both_commit_and_are_both_listed()
    {
        // [SCENARIO] L11: two people creating customers at the same moment must not conflict on the list partition
        // (it is not a stream both read); both customers are listed.
        await using var kernel = await StartAsync();

        var results = await Task.WhenAll(
            kernel.ExecuteAsync(Save(Item("k1", "Anna"))),
            kernel.ExecuteAsync(Save(Item("k2", "Berta"))),
            kernel.ExecuteAsync(Save(Item("k3", "Carl"))));

        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Canon.Json(r.Errors)));
        Assert.Equal([("ANNA", "k1"), ("BERTA", "k2"), ("CARL", "k3")], Keys(await PageAsync(kernel, ToyListModule.ByName, "all")));
    }
}

public sealed class InMemoryListIndexScenarios() : ListIndexScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresListIndexScenarios(PostgresServer server) : ListIndexScenarios(new PostgresKernelFactory(server));
