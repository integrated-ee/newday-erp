using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD95 (decision 13, review M3), no Docker: a company collation whose
/// key holds the reserved mark U+0003 could write a marked run of a person's digits, so it is refused as the key
/// separator is (<c>kernel.invalid-index-key</c>, rule <c>index-key-valid</c>), and nothing is stored.
/// </summary>
public sealed class CollationMarkTests
{
    private const string Items = "mark.item";
    private const string ByName = "mark.items-by-name";

    private static readonly CompanyId Company = TestContexts.Default.Company;

    private sealed record Item(string Name);

    [ContractName("mark.save-item")]
    private sealed record SaveItem(Guid CommandId, string Key, string Name) : Command(CommandId);

    private static StreamId ItemStream(string key) => StreamId.For(Items, Company.Value.ToString("D") + ":" + key);

    private sealed class ItemsModule : IModule
    {
        public string Name => "mark";

        public void Register(IModuleBuilder builder) => builder
            .Record<Item>(Items)
            .Handle<SaveItem>((c, _) => Decision.Save(ItemStream(c.Key), new Item(c.Name)))
            .ListIndex<Item>(ByName, 1, Items, (_, item, collation) => [new("all", ListKeys.Text(item.Name, collation))]);
    }

    /// <summary>A collation whose keys start with a marked run, which only the key helpers may write.</summary>
    private sealed class Marking() : TextCollation("x-marking")
    {
        public override string SortKey(string? text) => "\u00031\u0003" + ListKeys.Text(text);
    }

    private sealed class CollationModule(TextCollation collation) : IModule
    {
        public string Name => "mark.collation";

        public void Register(IModuleBuilder builder) => builder.Provide(TextCollations.Company, new Provider(collation));

        private sealed class Provider(TextCollation collation) : IChainedProvider<CompanyCollationRequest, TextCollation>, ITextCollationSource
        {
            public IReadOnlyList<TextCollation> Collations { get; } = [collation];

            public TextCollation Provide(CompanyCollationRequest request, TextCollation previous, IReadContext reads) => collation;
        }
    }

    [Fact]
    public void PD95_a_collation_key_holding_the_mark_is_refused_as_an_invalid_index_key()
    {
        // [SCENARIO] PD95 (review M3).
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new ItemsModule(), new CollationModule(new Marking())]));

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new SaveItem(Guid.NewGuid(), "k1", "Alpha")));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.InvalidIndexKey);
        Assert.Null(kernel.State<Item>(ItemStream("k1")));
    }
}
