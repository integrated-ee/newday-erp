using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

// The toy module of docs/specs/paged-read-models.md section 1 (#256): list indexes over a record category, an
// event-sourced projection (ToyModule's accounts) and a keyed sync projection (ToyCreditModule's credit used).

/// <summary>A listed toy item: a versioned record.</summary>
/// <param name="Name">The name; the by-name index lists it under its upper-cased (invariant) name.</param>
/// <param name="Group">The group: a second partition <c>group:{Group}</c>.</param>
/// <param name="Open">Listed in <see cref="ToyListModule.OpenByDue"/> only while open.</param>
/// <param name="Due">The open index's sort key, <c>yyyy-MM-dd</c>.</param>
/// <param name="Hidden">True to list it nowhere.</param>
public sealed record ListedItem(string Name, string Group, bool Open, DateOnly Due, bool Hidden);

/// <summary>One item to save.</summary>
public sealed record ListedItemInput(string Key, string Name, string Group, bool Open, DateOnly Due, bool Hidden = false);

/// <summary>Saves each item as a new version of its record, in one command (20 000 items take 20 commands).</summary>
[ContractName("toy-list.save-items")]
public sealed record SaveListedItems(Guid CommandId, IReadOnlyList<ListedItemInput> Items) : Command(CommandId);

/// <summary>A record whose one entry is given verbatim, for invalid entries (L8).</summary>
/// <param name="Partition">The entry's partition.</param>
/// <param name="SortKey">The entry's sort key.</param>
/// <param name="Twice">True to list the same entry twice.</param>
public sealed record RawListed(string Partition, string SortKey, bool Twice);

[ContractName("toy-list.save-raw")]
public sealed record SaveRawListed(Guid CommandId, string Key, string Partition, string SortKey, bool Twice) : Command(CommandId);

/// <summary>List indexes over three kinds of category.</summary>
public sealed class ToyListModule : IModule
{
    public const string Category = "toy-list.item";

    public const string RawCategory = "toy-list.raw";

    /// <summary>Partitions <c>all</c> and <c>group:{group}</c>, sort key the upper-cased name.</summary>
    public const string ByName = "toy-list.by-name";

    /// <summary>Partition <c>all</c>, open items only, sort key the due date.</summary>
    public const string OpenByDue = "toy-list.open-by-due";

    /// <summary>The raw record's own entry.</summary>
    public const string Raw = "toy-list.raw-entries";

    /// <summary>Toy accounts (an event-sourced projection of another module), partition <c>all</c>, by holder name.</summary>
    public const string AccountsByHolder = "toy-list.accounts-by-holder";

    /// <summary>Credit-used rows (a keyed sync projection of another module), partition <c>all</c>, by amount used.</summary>
    public const string CreditByUsed = "toy-list.credit-by-used";

    public const string NameRequired = "toy-list.name-required";

    public string Name => "toy-list";

    public static StreamId Item(string key) => StreamId.For(Category, key);

    public static StreamId RawItem(string key) => StreamId.For(RawCategory, key);

    public static string Group(string group) => "group:" + group;

    /// <summary>What the by-name index lists for an item: the reference the tests compare pages with.</summary>
    public static IReadOnlyList<ListIndexEntry> ByNameEntries(ListedItem item) =>
        item.Hidden ? [] : [new("all", item.Name.ToUpperInvariant()), new(Group(item.Group), item.Name.ToUpperInvariant())];

    /// <summary>What the open index lists for an item.</summary>
    public static IReadOnlyList<ListIndexEntry> OpenEntries(ListedItem item) =>
        item.Open && !item.Hidden ? [new("all", item.Due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))] : [];

    /// <summary>The credit-used sort key: cents, zero-padded.</summary>
    public static string UsedKey(decimal used) => ((long)(used * 100m)).ToString("D15", System.Globalization.CultureInfo.InvariantCulture);

    public void Register(IModuleBuilder builder) => builder
        .Record<ListedItem>(Category)
        .Record<RawListed>(RawCategory)
        .Handle<SaveListedItems>(Save)
        .Handle<SaveRawListed>((c, _) => Decision.Save(RawItem(c.Key), new RawListed(c.Partition, c.SortKey, c.Twice)))
        .ListIndex<ListedItem>(ByName, Category, (_, item) => ByNameEntries(item))
        .ListIndex<ListedItem>(OpenByDue, Category, (_, item) => OpenEntries(item))
        .ListIndex<RawListed>(Raw, RawCategory, (_, raw) => raw.Twice ? [new(raw.Partition, raw.SortKey), new(raw.Partition, raw.SortKey)] : [new(raw.Partition, raw.SortKey)])
        .ListIndex<ToyAccount>(AccountsByHolder, "toy.account", (_, account) => [new("all", account.Name.ToUpperInvariant())])
        .ListIndex<ToyCreditUsed>(CreditByUsed, ToyCreditModule.Category, (_, row) => [new("all", UsedKey(row.Used))]);

    private static Decision Save(SaveListedItems c, IReadContext reads)
    {
        if (c.Items.Any(i => string.IsNullOrWhiteSpace(i.Name)))
        {
            return Decision.Refuse(new TypedError(NameRequired, "An item needs a name.", "items", "name-required"));
        }

        var decision = Decision.None;
        foreach (var item in c.Items)
        {
            decision = decision.AndSave(Item(item.Key), new ListedItem(item.Name, item.Group, item.Open, item.Due, item.Hidden));
        }

        return decision;
    }

    /// <summary>The modules the list index scenarios install: toy accounts and invoices, credit used, and this module.</summary>
    public static IModule[] WithToys() => [new ToyModule(), new ToyCreditModule(), new ToyListModule()];
}
