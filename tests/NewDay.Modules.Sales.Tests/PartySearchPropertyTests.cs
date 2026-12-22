using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Tests.Toy;
using NewDay.Localization.EE.Tests;
using static NewDay.Modules.Sales.Tests.PartySearchBooks;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/global-search.md (#122) GS23 over random customers, vendors and toy parts of an Estonian company: each group
/// equals the brute-force answer over the spec's cards, ranked with the test's own model of the Estonian alphabet; the
/// same twice, after a rebuild and on both kernels.
/// </summary>
public sealed class PartySearchPropertyTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static readonly string[] Names =
        ["Põhja Puit OÜ", "PÕHJA PUIT OÜ", "Pohja Kala AS", "Šokolaad OÜ", "sokolaad oü", "Õun ja Ära AS", "Oun AS", "Žanr OÜ", "Mari Maasikas", "mari maasikas", "Mari-Liis Õun", "Puit", "Xenia Yoga"];

    private static readonly string?[] Registrations = [null, null, "10000001", "10000002", "10045678", "48001010007"];

    private static readonly string?[] VatNumbers = [null, null, "EE100000001", "EE110000001", "EE100000777"];

    private static readonly string?[] Emails = [null, null, "info@pohjapuit.ee", "mari@example.com", "mari.maasikas@example.com", "puit@example.com"];

    private static readonly (string Code, string Name)[] PartTexts = [("P-1", "Puit plank"), ("PUIT-1", "Uks"), ("10000001", "Mari uks"), ("Õ 1", "põhja PLANK"), ("EE1", "Example")];

    private static readonly string?[] TypeLists = [null, "customer", "vendor", "customer,toy-part", "vendor,customer"];

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(PartySearchBooks.Modules()));

    private sealed record World(SearchParty[] Customers, SearchParty[] Vendors, SearchPartInput[] Parts);

    private sealed record Query(int Text, int Start, int Length, bool Whole, bool Lower, int Types, int Limit);

    private static readonly Gen<SearchParty> PartyGen = Gen.Select(
        Gen.OneOf(Names), Gen.OneOf(Registrations), Gen.OneOf(VatNumbers), Gen.OneOf(Emails), Gen.Bool,
        (name, registration, vat, email, natural) => new SearchParty(Guid.NewGuid(), name, registration, vat, email, natural));

    private static readonly Gen<SearchPartInput[]> PartsGen = Gen.Bool.Array[PartTexts.Length].Select(kept =>
        PartTexts.Where((_, i) => kept[i]).Select(p => new SearchPartInput(Guid.NewGuid(), p.Code, p.Name, "Puit Mari", "10111")).ToArray());

    private static readonly Gen<Query> QueryGen = Gen.Select(
        Gen.Int[0, 999], Gen.Int[0, 9], Gen.Int[2, 6], Gen.Int[0, 3], Gen.Bool, Gen.Int[0, TypeLists.Length - 1], Gen.Int[1, 20],
        (text, start, length, whole, lower, types, limit) => new Query(text, start, length, whole == 0, lower, types, limit));

    private static Gen<(World World, Query[] Queries)> CaseGen(int parties) => Gen.Select(
        PartyGen.Array[1, parties], PartyGen.Array[0, 3], PartsGen, QueryGen.Array[4, 8],
        (customers, vendors, parts, queries) => (new World(customers, vendors, parts), queries));

    /// <summary>The records as the spec's cards describe them; the numbers are the series' in creation order.</summary>
    private static IEnumerable<OracleRecord> Records(World world) =>
        world.Customers.Select((c, i) => c.Record("customer", FormattableString.Invariant($"C-{i + 1:D4}")))
            .Concat(world.Vendors.Select((v, i) => v.Record("vendor", FormattableString.Invariant($"V-{i + 1:D4}"))))
            .Concat(world.Parts.Select(p => new OracleRecord(
                "toy-part", p.Code, p.Code, p.Name,
                [new(p.Code, SearchTermKind.Code), new(p.Name, SearchTermKind.Name), new(p.OwnerName!, SearchTermKind.Name, Personal: true)])));

    /// <summary>A whole text of the world, or two to six runes from its start, a word start or its middle.</summary>
    private static string TextOf(OracleRecord[] records, Query query)
    {
        string[] texts = [.. records.SelectMany(r => r.Terms).Select(t => t.Text)];
        var text = texts[query.Text % texts.Length];
        int[] starts = [0, 0, .. Enumerable.Range(1, text.Length - 1).Where(i => char.IsLetterOrDigit(text[i]) && !char.IsLetterOrDigit(text[i - 1])), text.Length / 2];
        var q = query.Whole ? text : SearchOracle.Runes(text[starts[query.Start % starts.Length]..], query.Length);
        q = ListKeys.SearchText(q).EnumerateRunes().Count() < GlobalSearch.MinLength ? "pu" : q;
        return query.Lower ? q.ToLowerInvariant() : q;
    }

    private static async Task SaveAsync(PartySearchBooks books, World world)
    {
        await books.GivenAsync([.. world.Customers.Select(c => c.AsCustomer())]);
        await books.GivenAsync([.. world.Vendors.Select(v => v.AsVendor("10111"))]);
        if (world.Parts.Length > 0)
        {
            await books.GivenAsync(new SaveSearchParts(Id(), world.Parts));
        }
    }

    private static async Task<PartySearchBooks> InMemoryAsync(World world)
    {
        var books = InMemory(Catalog.Value, new TestClock(Start));
        await books.GivenAsync(NewCompany(), ApplyPack());
        await SaveAsync(books, world);
        return books;
    }

    private static string[] Full(SearchResult result) => [.. result.Groups.Select(SearchLines.Full)];

    private static async Task AssertOracleAsync(PartySearchBooks books, PartySearchBooks? reference, World world, Query[] queries)
    {
        var all = Records(world).ToArray();
        var asked = new List<(string Q, string? Types, int Limit, string[] Answer)>();
        foreach (var query in queries)
        {
            var q = TextOf(all, query);
            var types = TypeLists[query.Types];
            var expected = SearchOracle.Groups(all.Where(r => types is null || types.Split(',').Contains(r.Entity)), q, query.Limit, EstonianAlphabetModel.Comparer);

            var answer = Full(await books.Search.SearchAsync(q, types, query.Limit));

            Assert.True(expected.SequenceEqual(answer), $"q='{q}' types={types} limit={query.Limit}\nexpected\n{string.Join('\n', expected)}\nactual\n{string.Join('\n', answer)}");
            Assert.Equal(answer, Full(await books.Search.SearchAsync(q, types, query.Limit)));
            if (reference is not null)
            {
                Assert.Equal(answer, Full(await reference.Search.SearchAsync(q, types, query.Limit)));
            }

            asked.Add((q, types, query.Limit, answer));
        }

        var rebuilt = await books.RebuildAsync();
        foreach (var (q, types, limit, answer) in asked)
        {
            Assert.Equal(answer, Full(await rebuilt.SearchAsync(q, types, limit)));
        }
    }

    [Fact]
    public Task GS23_every_group_equals_the_brute_force_answer_twice_and_replayed() =>
        Check.SampleAsync(CaseGen(12), async sample =>
        {
            // [SCENARIO] GS23, in memory. At most 15 parties, so every read is far within PersonalBudget.
            await using var books = await InMemoryAsync(sample.World);
            await AssertOracleAsync(books, null, sample.World, sample.Queries);
        }, iter: 60, threads: Environment.ProcessorCount);

    [Fact]
    public Task GS23_postgresql_answers_as_the_oracle_and_the_in_memory_kernel_before_and_after_a_rebuild() =>
        Check.SampleAsync(CaseGen(8), async sample =>
        {
            // [SCENARIO] GS23, GS52 on PostgreSQL.
            await using var reference = await InMemoryAsync(sample.World);
            await using var books = await PartySearchBooks.StartAsync(Postgres, postgres);
            await SaveAsync(books, sample.World);
            await AssertOracleAsync(books, reference, sample.World, sample.Queries);
        }, iter: 4, threads: 1);
}
