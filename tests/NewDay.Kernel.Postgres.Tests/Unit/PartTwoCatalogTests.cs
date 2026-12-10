using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #28/#29 catalog checks at startup: a category has one owner and one kind (event stream, record or
/// sync projection), and read models have well-formed, unique names and positive versions. A broken
/// installation must fail when the host starts, not when the first command writes the wrong table.
/// </summary>
public sealed class PartTwoCatalogTests
{
    public sealed record Row(string Value);

    /// <summary>A module that registers whatever the test gives it.</summary>
    private sealed class Registers(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }

    private static Registers Module(string name, Action<IModuleBuilder> register) => new(name, register);

    /// <summary>Builds a catalog with the toy module first, so the sync projections' event type is registered.</summary>
    private static ModuleCatalog Build(params IModule[] modules) => ModuleCatalog.Build([new ToyModule(), .. modules]);

    /// <summary>Fails unless building throws a <see cref="ModuleCatalogException"/> that names <paramref name="subject"/> (any problem when empty).</summary>
    private static void AssertRejected(string subject, params IModule[] modules)
    {
        var refused = Assert.Throws<ModuleCatalogException>(() => Build(modules));
        var text = refused.Message + "\n" + string.Join("\n", refused.Problems);
        Assert.True(subject.Length == 0 || text.Contains(subject, StringComparison.Ordinal), $"The problem must name '{subject}', but was: {text}");
    }

    private static void Projection(IModuleBuilder b, string category) => b.Projection<Row>(category, (s, _) => s);

    private static void Record(IModuleBuilder b, string category) => b.Record<Row>(category);

    private static void Sync(IModuleBuilder b, string category) =>
        b.SyncProjection<InvoiceIssued, Row>(category, e => e.AccountNo, (_, e) => new Row(e.InvoiceNo));

    private static void ReadModel(IModuleBuilder b, string name, int version) =>
        b.ReadModel<Row>(name, version, (_, _) => { });

    private static void Register(IModuleBuilder b, string kind, string category)
    {
        switch (kind)
        {
            case "projection":
                Projection(b, category);
                break;
            case "record":
                Record(b, category);
                break;
            default:
                Sync(b, category);
                break;
        }
    }

    [Fact]
    public void The_catalog_lists_records_sync_projections_and_read_models_with_their_types()
    {
        // [SCENARIO] #28/#29: the kernel and the surfaces route by kind (records to the change log, sync
        // rows to the commit fold, read models to the projector), so the catalog must report each.
        var catalog = ModuleCatalog.Build(PartTwoModules.All());

        Assert.Equal(typeof(ToyCustomer), catalog.Records[ToyCustomerModule.Category]);
        Assert.Equal(typeof(ToyCreditUsed), catalog.SyncProjections[ToyCreditModule.Category]);
        Assert.Equal(typeof(ToyLargeInvoices), catalog.SyncProjections[ToyCreditModule.LargeCategory]);
        Assert.Equal(new ReadModelInfo(ToyBalancesModule.Model, 1, typeof(ToyBalanceRow), "toy-balances"), catalog.ReadModels[ToyBalancesModule.Model]);
        Assert.True(catalog.IsRecord(ToyCustomerModule.Category));
        Assert.False(catalog.IsRecord("toy.account"));
        Assert.False(catalog.IsRecord(ToyCreditModule.Category));
        Assert.True(catalog.IsSyncProjection(ToyCreditModule.Category));
        Assert.False(catalog.IsSyncProjection(ToyCustomerModule.Category));
        Assert.False(catalog.IsSyncProjection("toy.account"));
        Assert.Equal(typeof(RestoreRecordVersion), catalog.CommandType("record.restore-version"));
    }

    public static TheoryData<string, string> CategoryClashes => new()
    {
        { "projection", "record" },
        { "record", "projection" },
        { "record", "record" },
        { "record", "sync" },
        { "sync", "record" },
        { "sync", "projection" },
        { "projection", "sync" },
        { "sync", "sync" },
    };

    [Theory]
    [MemberData(nameof(CategoryClashes))]
    public void The_same_category_registered_twice_across_kinds_and_modules_fails_the_build(string first, string second)
    {
        // [SCENARIO] #28/#29: a category maps to exactly one table and one writer; two registrations,
        // whether of the same kind or not, would make reads and rebuilds ambiguous.
        AssertRejected(
            "shared.thing",
            Module("one", b => Register(b, first, "shared.thing")),
            Module("two", b => Register(b, second, "shared.thing")));
        AssertRejected(
            "shared.thing",
            Module("one", b =>
            {
                Register(b, first, "shared.thing");
                Register(b, second, "shared.thing");
            }));
    }

    [Theory]
    [InlineData("balances")]
    [InlineData("Toy.Balances")]
    [InlineData("toy..balances")]
    [InlineData("toy.balances.")]
    [InlineData("toy balances")]
    [InlineData("")]
    public void A_read_model_name_that_is_not_shaped_like_a_contract_name_fails_the_build(string name)
    {
        // [SCENARIO] #28: read model names are stable public identifiers (API routes, the projector's
        // cursor), so they follow the contract-name rules.
        AssertRejected(name, Module("one", b => ReadModel(b, name, 1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_read_model_version_below_1_fails_the_build(int version)
    {
        // [SCENARIO] #28: version 0 means "never built" in ReadModelStatus, so a definition starts at 1.
        AssertRejected("one.rows", Module("one", b => ReadModel(b, "one.rows", version)));
    }

    [Fact]
    public void Two_read_models_with_the_same_name_fail_the_build_within_and_across_modules()
    {
        // [SCENARIO] #28: two folds into one set of rows would corrupt both.
        AssertRejected("shared.rows", Module("one", b => ReadModel(b, "shared.rows", 1)), Module("two", b => ReadModel(b, "shared.rows", 2)));
        AssertRejected(
            "shared.rows",
            Module("one", b =>
            {
                ReadModel(b, "shared.rows", 1);
                ReadModel(b, "shared.rows", 1);
            }));
    }

    [Fact]
    public void Valid_registrations_of_every_kind_side_by_side_build()
    {
        // [SCENARIO] Control: the checks above must not reject distinct categories and names, so the
        // rejections above are about the clash and nothing else.
        var catalog = Build(
            Module("one", b =>
            {
                Projection(b, "one.stream");
                Record(b, "one.record");
                Sync(b, "one.sync");
                ReadModel(b, "one.rows", 1);
            }),
            Module("two", b => ReadModel(b, "two.rows", 3)));

        Assert.Equal(typeof(Row), catalog.Records["one.record"]);
        Assert.Equal(typeof(Row), catalog.SyncProjections["one.sync"]);
        Assert.Equal(3, catalog.ReadModels["two.rows"].Version);
        Assert.Equal("two", catalog.ReadModels["two.rows"].Module);
    }
}
