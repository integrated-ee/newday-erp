using CsCheck;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/paged-read-models.md L1 (registration) and L5 (cursors), no Docker. A list index that cannot work is a
/// catalog problem at startup, not a list that silently stays empty; a cursor survives the round trip through
/// <c>X-Next-After</c> and a forged one is refused.
/// </summary>
public sealed class ListIndexRegistrationTests
{
    private const string Items = "toy.items";
    private const string Accounts = "toy.accounts";

    private sealed record Item(string Name);

    private sealed record Account(string Holder);

    private sealed class Module(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }

    private static IReadOnlyList<ListIndexEntry> ByName(StreamId stream, Item item) => [new("all", item.Name)];

    private static Module Owner() => new("owner", b => b
        .Record<Item>(Items)
        .Projection<Account>(Accounts, (state, _) => state));

    // ---- L1 ------------------------------------------------------------------------------------------

    [Fact]
    public void L1_indexes_over_a_record_category_and_an_event_sourced_projection_of_another_module_build()
    {
        // [SCENARIO] L1: payments indexes its own open items; sales indexes its customers (records) and invoices
        // (event streams); one module may index another's category, as payments extends sales' customer record.
        var lists = new Module("lists", b => b
            .ListIndex<Item>("lists.items-by-name", Items, ByName)
            .ListIndex<Account>("lists.accounts-by-holder", Accounts, (_, a) => [new("all", a.Holder)]));

        var catalog = ModuleCatalog.Build([Owner(), lists]);

        Assert.NotNull(catalog);
    }

    [Theory]
    [InlineData("Items")]
    [InlineData("items")]
    [InlineData("lists..items")]
    [InlineData("")]
    public void L1_a_name_not_shaped_like_a_contract_name_is_refused(string name)
    {
        var lists = new Module("lists", b => b.ListIndex<Item>(name, Items, ByName));

        var failure = Record.Exception(() => ModuleCatalog.Build([Owner(), lists]));

        Assert.True(failure is ArgumentException or ModuleCatalogException, $"Expected an argument error or a catalog problem, got {failure?.GetType().Name ?? "none"}.");
    }

    [Fact]
    public void L1_the_same_index_name_twice_is_a_catalog_problem_naming_both_modules()
    {
        var first = new Module("first", b => b.ListIndex<Item>("lists.items", Items, ByName));
        var second = new Module("second", b => b.ListIndex<Item>("lists.items", Items, ByName));

        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Owner(), first, second]));

        var problem = Assert.Single(failure.Problems, p => p.Contains("'lists.items'", StringComparison.Ordinal));
        Assert.Contains("first", problem, StringComparison.Ordinal);
        Assert.Contains("second", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void L1_an_index_over_a_category_nobody_registers_is_a_catalog_problem()
    {
        var lists = new Module("lists", b => b.ListIndex<Item>("lists.items", "toy.nowhere", ByName));

        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Owner(), lists]));

        Assert.Contains(failure.Problems, p => p.Contains("'lists.items'", StringComparison.Ordinal) && p.Contains("'toy.nowhere'", StringComparison.Ordinal));
    }

    [Fact]
    public void L1_an_index_whose_state_type_is_not_the_categorys_is_a_catalog_problem()
    {
        var lists = new Module("lists", b => b.ListIndex<Account>("lists.items", Items, (_, a) => [new("all", a.Holder)]));

        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Owner(), lists]));

        Assert.Contains(failure.Problems, p => p.Contains("'lists.items'", StringComparison.Ordinal) && p.Contains(nameof(Account), StringComparison.Ordinal) && p.Contains(nameof(Item), StringComparison.Ordinal));
    }

    // ---- L5 ------------------------------------------------------------------------------------------

    private static readonly Gen<string> AnyText = Gen.OneOf(
        Gen.String[Gen.Char["a-zA-Z0-9:|/ -"], 0, 30],
        Gen.String[Gen.Char['\u0001', '߿'], 0, 20],
        Gen.Const("Põhja Puit OÜ|2026-11-05|SI-0000000010"));

    [Fact]
    public void L5_a_cursor_survives_encode_and_decode_for_any_sort_and_stream_key()
    {
        // [SCENARIO] L5: the cursor goes out in X-Next-After and comes back as ?after=; any key text (non-ASCII names,
        // '|' and ':' separators, '/') must come back exactly, and the text must be safe in a URL and a header.
        Gen.Select(AnyText, AnyText).Sample((sortKey, streamKey) =>
        {
            var cursor = new ListIndexCursor(sortKey, streamKey);

            var text = cursor.Encode();

            Assert.Matches("^[A-Za-z0-9._-]+$", text);
            Assert.Equal(cursor, ListIndexCursor.Decode(text));
        });
    }

    [Fact]
    public void L5_different_cursors_encode_differently()
    {
        // A cursor that drops the stream key (or merges it with the sort key) would stop between equal sort keys wrongly.
        Assert.NotEqual(new ListIndexCursor("SAME", "k8").Encode(), new ListIndexCursor("SAME", "k9").Encode());
        Assert.NotEqual(new ListIndexCursor("a|b", "c").Encode(), new ListIndexCursor("a", "b|c").Encode());
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("k1.QUJD")]
    [InlineData("!!!")]
    public void L5_text_the_encoder_did_not_make_is_a_format_error(string text)
    {
        // [SCENARIO] L5, L28: a forged or truncated ?after= is 400 query.invalid-paging, never a page from somewhere.
        // "k1.QUJD" is QueryPaging's cursor format: a list's old cursor is not a list index cursor.
        Assert.Throws<FormatException>(() => ListIndexCursor.Decode(text));
    }
}
