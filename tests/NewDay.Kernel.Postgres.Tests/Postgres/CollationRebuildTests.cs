using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Review finding M1 on PR #736 (docs/specs/list-usability-2.md section 7, #327): a collated list index's keys depend on
/// the company collation providers and their collations' versions, which belong to other modules than the index. When
/// they change (a pack's collation gets a new version, a refining module is installed or removed), the next start
/// rebuilds the index, so the written keys equal what an in-memory replay computes. Each test has its own database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CollationRebuildTests(PostgresServer server)
{
    private const string Items = "collated.item";

    /// <summary>The key-format suffix every index's built-from carries since #752 (personal-data decision 13).</summary>
    private const string Keys = "|keys:2";
    private const string Countries = "collated.country";
    private const string ByName = "collated.items-by-name";

    private static readonly CompanyId Company = Ctx.Company;

    public sealed record CollatedItem(string Name);

    public sealed record CompanyCountry(string Code);

    [ContractName("collated.save-item")]
    public sealed record SaveCollatedItem(Guid CommandId, string Key, string Name) : Command(CommandId);

    [ContractName("collated.save-country")]
    public sealed record SaveCompanyCountry(Guid CommandId, string Code) : Command(CommandId);

    private static StreamId Item(string key) => StreamId.For(Items, Company.Value.ToString("D") + ":" + key);

    private static StreamId Country(CompanyId company) => StreamId.For(Countries, company.Value.ToString("D"));

    /// <summary>Items, the company's country, and an index of items by name in the company's collation.</summary>
    private sealed class ItemsModule : IModule
    {
        public string Name => "collated";

        public void Register(IModuleBuilder builder) => builder
            .Record<CollatedItem>(Items)
            .Record<CompanyCountry>(Countries)
            .Handle<SaveCollatedItem>((c, _) => Decision.Save(Item(c.Key), new CollatedItem(c.Name)))
            .Handle<SaveCompanyCountry>((c, _) => Decision.Save(Country(Company), new CompanyCountry(c.Code)))
            .ListIndex<CollatedItem>(ByName, 1, Items, (_, item, collation) => [new("all", ListKeys.Text(item.Name, collation))]);
    }

    /// <summary>A collation that marks its keys with its version.</summary>
    private sealed class Marked(int version) : TextCollation("x-marked", version)
    {
        public override string SortKey(string? text) => Version.ToString(System.Globalization.CultureInfo.InvariantCulture) + ListKeys.Text(text);
    }

    /// <summary>A pack: <see cref="Marked"/> at <paramref name="version"/> for a company whose country is <c>XX</c>.</summary>
    private sealed class PackModule(int version) : IModule
    {
        public string Name => "collated.pack";

        public void Register(IModuleBuilder builder) => builder.Provide(TextCollations.Company, new Provider(new Marked(version)));

        private sealed class Provider(TextCollation collation) : IChainedProvider<CompanyCollationRequest, TextCollation>, ITextCollationSource
        {
            public IReadOnlyList<TextCollation> Collations { get; } = [collation];

            public TextCollation Provide(CompanyCollationRequest request, TextCollation previous, IReadContext reads) =>
                reads.Use<CompanyCountry, string?>(Country(request.Company), c => c?.Code) == "XX" ? collation : previous;
        }
    }

    private static IModule[] Modules(int? pack) => pack is { } v ? [new ItemsModule(), new PackModule(v)] : [new ItemsModule()];

    private static readonly Command[] History =
    [
        new SaveCompanyCountry(Guid.NewGuid(), "XX"),
        new SaveCollatedItem(Guid.NewGuid(), "k1", "Beta"),
        new SaveCollatedItem(Guid.NewGuid(), "k2", "alpha"),
    ];

    private static async Task<string[]> KeysAsync(IStateStore store) =>
        [.. (await ListIndexScenarios.AllAsync(store, ByName, "all", 3)).Select(r => r.SortKey)];

    private static async Task<string[]> ReplayKeysAsync(int? pack)
    {
        var reference = new InMemoryKernel(ModuleCatalog.Build(Modules(pack)));
        await reference.GivenAsync(History);
        return await KeysAsync(reference);
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task M1_a_new_collation_version_or_a_pack_installed_or_removed_rebuilds_the_collated_index_on_the_next_start()
    {
        // [SCENARIO] Review M1: no index version changes, only what the company collates by; each start lists the items
        // as a replay with the same modules does.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connectionString, Modules(null), cancellationToken: Ct))
        {
            foreach (var command in History)
            {
                Assert.True((await before.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct)).Committed);
            }

            Assert.Equal(["ALPHA", "BETA"], await KeysAsync(before));
            Assert.Equal(Items + Keys, await ScalarAsync(connectionString, $"SELECT category FROM list_index WHERE name = '{ByName}'"));
        }

        foreach (var pack in new int?[] { 1, 2, null, 2 })
        {
            await using var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(pack), cancellationToken: Ct);
            var expected = await ReplayKeysAsync(pack);

            Assert.Equal(expected, await KeysAsync(kernel));
            Assert.Equal(pack is { } v ? [$"{v}ALPHA", $"{v}BETA"] : ["ALPHA", "BETA"], expected);
            Assert.Equal(
                (pack is null ? Items : Items + "|collation:" + kernel.Catalog.CollationFingerprint) + Keys,
                await ScalarAsync(connectionString, $"SELECT category FROM list_index WHERE name = '{ByName}'"));
        }
    }

    [Fact]
    public async Task M1_an_unchanged_collation_does_not_rebuild_the_index()
    {
        // The fingerprint is compared, not refreshed on each start: an unchanged one keeps the built time.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var first = await PostgresKernel.CreateAsync(connectionString, Modules(1), cancellationToken: Ct))
        {
            Assert.True((await first.ExecuteAsync(Ctx, CommandPlan.Of(History[0]), Ct)).Committed);
        }

        var built = await ScalarAsync(connectionString, $"SELECT built_at FROM list_index WHERE name = '{ByName}'");
        await using var second = await PostgresKernel.CreateAsync(connectionString, Modules(1), cancellationToken: Ct);
        Assert.True((await second.ExecuteAsync(Ctx, CommandPlan.Of(History[1]), Ct)).Committed);

        Assert.Equal(built, await ScalarAsync(connectionString, $"SELECT built_at FROM list_index WHERE name = '{ByName}'"));
        Assert.Equal(["1BETA"], await KeysAsync(second));
    }
}
