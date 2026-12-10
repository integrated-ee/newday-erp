namespace NewDay.Kernel.Postgres.Tests;

// Toy modules for the review findings on PR #271 (docs/specs/paged-read-models.md, ADR 0015): names keyed with
// ListKeys (cut at 100 characters), a synchronous projection whose entries depend on how many events it folded, and a
// list index whose definition version changes or that is removed and registered again.

/// <summary>A named item: a versioned record listed by its name as <see cref="ListKeys.Text"/> spells it.</summary>
/// <param name="Name">The name.</param>
public sealed record TextItem(string Name);

[ContractName("text-list.save")]
public sealed record SaveTextItem(Guid CommandId, string Key, string Name) : Command(CommandId);

/// <summary>
/// Items (keyed <c>{company}:{key}</c>) listed per company by <see cref="ListKeys.Text"/> of their name and looked up
/// by word start (<see cref="ListKeys.Lookup"/>), as the shipped lists and lookups spell their keys.
/// </summary>
public sealed class TextListModule : IModule
{
    public const string Category = "text-list.item";

    public const string ByName = "text-list.by-name";

    public const string Lookup = "text-list.lookup";

    public string Name => "text-list";

    public static StreamId Item(CompanyId company, string key) => StreamId.For(Category, ListKeys.Company(company) + ":" + key);

    /// <summary>The option of an item: its key within the company and its name.</summary>
    public static LookupOption Option(StreamId stream, TextItem item) => new(stream.Key[(stream.Key.IndexOf(':', StringComparison.Ordinal) + 1)..], item.Name);

    public void Register(IModuleBuilder builder) => builder
        .Record<TextItem>(Category)
        .Handle<SaveTextItem>((c, reads) => Decision.Save(Item(reads.Context.Company, c.Key), new TextItem(c.Name)))
        .ListIndex<TextItem>(ByName, Category, (stream, item) => [new(ListKeys.Company(stream), ListKeys.Text(item.Name))])
        .ListIndex<TextItem>(Lookup, Category, (stream, item) => ListKeys.Lookup(ListKeys.Company(stream), ListKeys.Text(item.Name), Option(stream, item)));
}

[ContractName("tick.tick")]
public sealed record Tick(Guid CommandId, string Ticker, string Row) : Command(CommandId);

[ContractName("tick.ticked")]
public sealed record Ticked(string Row) : Event;

/// <summary>A ticker stream's state.</summary>
public sealed record Ticker(int Ticks);

/// <summary>A synchronous projection row counting the ticks of every ticker that named it.</summary>
public sealed record TickRow(int Count);

/// <summary>
/// Ticks fold into a keyed synchronous projection row shared by every ticker; the row's list entry is invalid (an
/// empty sort key) at exactly two ticks. Two tickers ticking the same row do not read each other's stream, so the
/// second tick's entry becomes invalid only through the row the commit folds from its committed state (review m5).
/// </summary>
public sealed class TickModule : IModule
{
    public const string TickerCategory = "tick.ticker";

    public const string RowCategory = "tick.row";

    public const string Rows = "tick.rows";

    public string Name => "tick";

    public static StreamId Row(string key) => StreamId.For(RowCategory, key);

    public void Register(IModuleBuilder builder) => builder
        .Event<Ticked>()
        .Projection<Ticker>(TickerCategory, (state, e) => e is Ticked ? new Ticker((state?.Ticks ?? 0) + 1) : state)
        .SyncProjection<Ticked, TickRow>(RowCategory, e => e.Row, (row, _) => new TickRow((row?.Count ?? 0) + 1))
        .ListIndex<TickRow>(Rows, RowCategory, (_, row) => [new("all", row.Count == 2 ? "" : row.Count.ToString("D5", System.Globalization.CultureInfo.InvariantCulture))])
        .Handle<Tick>((c, _) => Decision.Emit(StreamId.For(TickerCategory, c.Ticker), new Ticked(c.Row)));
}

/// <summary>An item a versioned index lists.</summary>
public sealed record VersionedItem(string Name);

[ContractName("versioned.save")]
public sealed record SaveVersionedItem(Guid CommandId, string Key, string Name) : Command(CommandId);

/// <summary>The items, without any index over them.</summary>
public sealed class VersionedItemsModule : IModule
{
    public const string Category = "versioned.item";

    public string Name => "versioned";

    public static StreamId Item(string key) => StreamId.For(Category, key);

    public void Register(IModuleBuilder builder) => builder
        .Record<VersionedItem>(Category)
        .Handle<SaveVersionedItem>((c, _) => Decision.Save(Item(c.Key), new VersionedItem(c.Name)));
}

/// <summary>
/// An index over <see cref="VersionedItemsModule"/>'s items whose definition depends on its version: version 1 lists
/// an item under its upper-cased name, version 2 under <c>v2:</c> and its lower-cased name.
/// </summary>
/// <param name="version">The definition version.</param>
public sealed class VersionedIndexModule(int version) : IModule
{
    public const string ByName = "versioned-index.by-name";

    public string Name => "versioned-index";

    /// <summary>The sort key the given version lists a name under.</summary>
    public static string Key(int version, string name) => version == 1 ? name.ToUpperInvariant() : "v2:" + name.ToLowerInvariant();

    public void Register(IModuleBuilder builder) => builder
        .ListIndex<VersionedItem>(ByName, version, VersionedItemsModule.Category, (_, item) => [new("all", Key(version, item.Name))]);
}
