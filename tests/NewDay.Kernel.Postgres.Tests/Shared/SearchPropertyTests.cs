using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/global-search.md (#122) "Invariants", over random worlds of toy parts and toy secrets in two companies: the
/// oracle and determinism (GS23), no unreadable record (GS35), no leak (GS33, GS34) and what the index holds (GS3's rule
/// as an exact layout). The same with customers and vendors is <c>PartySearchPropertyTests</c>.
/// </summary>
public abstract class SearchPropertyTests(IKernelFactory factory, PropertyBudget budget)
{
    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000122b1"));

    private static readonly string[] PartCodes = ["P-1", "P-10", "P-100", "p-1", "PUIT", "Puit-2", "DOOR", "Door 1", "10111", "ÕUN 1", "X.Y/1"];

    private static readonly string[] SecretCodes = ["S-1", "S-10", "PUIT", "DOOR 2", "10111"];

    private static readonly string[] Names = ["Puit plank", "puit PLANK", "Põhja puit", "Pohja uks", "Door 1", "Uks, tamm (suur)", "Õunapuu", "P-1 varu", "Al"];

    private static readonly string?[] Owners = [null, "Mari Maasikas", "MARI MAASIKAS", "Põhja Puit OÜ", "Pohja Kala", "Õnne Ott", "Al", "Door Puit"];

    private static readonly string?[] TypeLists = [null, SearchToyModule.PartEntity, SearchToyModule.SecretEntity, "toy-secret,toy-part"];

    private static readonly IComparer<string> InvariantTitles = Comparer<string>.Create((a, b) =>
        string.CompareOrdinal(a.ToUpperInvariant(), b.ToUpperInvariant()));

    private sealed record World(SearchPartInput[] Parts, SearchSecretInput[] Secrets, SearchPartInput[] PartsOfB, SearchSecretInput[] SecretsOfB);

    private sealed record Search(int Text, int Start, int Length, bool Lower, int Types, int Limit, bool PartsReadable, bool SecretsReadable);

    private static readonly Gen<SearchPartInput> PartGen = Gen.Select(Gen.OneOf(PartCodes), Gen.OneOf(Names), Gen.OneOf(Owners), (code, name, owner) =>
        new SearchPartInput(Guid.NewGuid(), code, name, owner));

    private static readonly Gen<SearchSecretInput> SecretGen = Gen.Select(Gen.OneOf(SecretCodes), Gen.OneOf(Names), (code, name) => new SearchSecretInput(code, name));

    private static readonly Gen<Search> SearchGen = Gen.Select(
        Gen.Int[0, 999], Gen.Int[0, 9], Gen.Int[2, 6], Gen.Bool, Gen.Int[0, TypeLists.Length - 1], Gen.Int[1, 8], Gen.Bool, Gen.Bool,
        (text, start, length, lower, types, limit, parts, secrets) => new Search(text, start, length, lower, types, limit, parts, secrets));

    private Gen<(World World, Search[] Searches)> CaseGen => Gen.Select(
        PartGen.Array[0, budget.MaxLength], SecretGen.Array[0, 5], PartGen.Array[0, 3], SecretGen.Array[0, 2], SearchGen.Array[4, 8],
        (parts, secrets, partsOfB, secretsOfB, searches) => (
            new World(
                [.. parts.DistinctBy(p => p.Code)], [.. secrets.DistinctBy(s => s.Code)], [.. partsOfB.DistinctBy(p => p.Code)], [.. secretsOfB.DistinctBy(s => s.Code)]),
            searches));

    private static IEnumerable<OracleRecord> Records(World world) =>
        world.Parts.Select(p => new OracleRecord(SearchToyModule.PartEntity, p.Code, p.Code, p.Name, TermsOf(p)))
            .Concat(world.Secrets.Select(s => new OracleRecord(
                SearchToyModule.SecretEntity, s.Code, s.Code, s.Name, [new(s.Code, SearchTermKind.Code), new(s.Name, SearchTermKind.Name)])));

    private static SearchTerm[] TermsOf(SearchPartInput p) =>
    [
        new(p.Code, SearchTermKind.Code), new(p.Name, SearchTermKind.Name), .. new[] { p.OwnerName }.OfType<string>().Select(o => new SearchTerm(o, SearchTermKind.Name, Personal: true)),
    ];

    /// <summary>Two to six runes of one of the world's texts (company B's too), from its start, a word start or anywhere.</summary>
    private static string QueryOf(World world, Search search)
    {
        string[] texts =
        [
            .. world.Parts.Concat(world.PartsOfB).SelectMany(p => new[] { p.Code, p.Name, p.OwnerName }).OfType<string>(),
            .. world.Secrets.Concat(world.SecretsOfB).SelectMany(s => new[] { s.Code, s.Name }),
            "Puit plank",
        ];
        var text = texts[search.Text % texts.Length];
        int[] starts = [0, 0, .. Enumerable.Range(1, text.Length - 1).Where(i => char.IsLetterOrDigit(text[i]) && !char.IsLetterOrDigit(text[i - 1])), text.Length / 2];
        var q = SearchOracle.Runes(text[starts[search.Start % starts.Length]..], search.Length);
        return ListKeys.SearchText(q).EnumerateRunes().Count() < GlobalSearch.MinLength ? "pu" : search.Lower ? q.ToLowerInvariant() : q;
    }

    private async Task<IKernelUnderTest> StartAsync(World world)
    {
        var kernel = await factory.StartAsync(new SearchToyModule());
        await SaveAsync(kernel, world);
        return kernel;
    }

    private static async Task SaveAsync(IKernelUnderTest kernel, World world)
    {
        foreach (var (context, parts, secrets) in new[] { (Ctx, world.Parts, world.Secrets), (Ctx with { Company = CompanyB }, world.PartsOfB, world.SecretsOfB) })
        {
            if (parts.Length > 0)
            {
                await kernel.GivenAsync(context, new SaveSearchParts(Guid.NewGuid(), parts));
            }

            if (secrets.Length > 0)
            {
                await kernel.GivenAsync(context, new SaveSearchSecrets(Guid.NewGuid(), secrets));
            }
        }
    }

    private static string[] Full(SearchResult result) => [.. result.Groups.Select(SearchLines.Full)];

    [Fact]
    public Task GS23_every_group_equals_the_brute_force_answer_twice_replayed_and_on_both_kernels() =>
        Check.SampleAsync(CaseGen, async sample =>
        {
            // [SCENARIO] GS23. The world is within budget: far fewer than 1 000 rows, and the limit is raised to the number
            // of matching secrets (a type without personal terms is only ranked whole up to the limit).
            await using var kernel = await StartAsync(sample.World);
            var books = SearchScenarios.Books(kernel);
            var reference = new InMemoryKernel(new SearchToyModule());
            await using var inMemory = new InMemoryUnderTest(reference);
            await SaveAsync(inMemory, sample.World);
            var asked = new List<(string Q, string? Types, int Limit, string[] Answer)>();
            foreach (var search in sample.Searches)
            {
                var q = QueryOf(sample.World, search);
                var types = TypeLists[search.Types];
                var records = Records(sample.World).Where(r => types is null || types.Split(',').Contains(r.Entity)).ToArray();
                var limit = Math.Max(search.Limit, records.Count(r => r.Entity == SearchToyModule.SecretEntity && SearchOracle.Match(r, q) is not null));
                var expected = SearchOracle.Groups(records, q, limit, InvariantTitles);

                var answer = Full(await books.SearchAsync(q, types, limit));

                Assert.True(expected.SequenceEqual(answer), $"q='{q}' types={types} limit={limit}\nexpected\n{string.Join('\n', expected)}\nactual\n{string.Join('\n', answer)}");
                Assert.Equal(answer, Full(await books.SearchAsync(q, types, limit)));
                Assert.Equal(answer, Full(await SearchBooks.Of(reference).SearchAsync(q, types, limit)));
                asked.Add((q, types, limit, answer));
            }

            var replayed = await SearchScenarios.RebuiltAsync(kernel);
            foreach (var (q, types, limit, answer) in asked)
            {
                Assert.Equal(answer, Full(await replayed.SearchAsync(q, types, limit)));
            }
        }, iter: budget.Iterations, threads: budget.Threads);

    [Fact]
    public Task GS35_every_hit_is_readable_of_the_company_and_opens_and_unreadable_records_leave_no_trace() =>
        Check.SampleAsync(CaseGen, async sample =>
        {
            // [SCENARIO] GS35 and the "No leak" invariant: with a random predicate, every hit is of a readable type and of
            // the scope's company and its record read returns the same stream; and the answer equals, byte for byte, the
            // answer of the world without the records the reader may not read.
            await using var kernel = await StartAsync(sample.World);
            var books = SearchScenarios.Books(kernel);
            foreach (var search in sample.Searches)
            {
                bool Readable(string entity) => entity == SearchToyModule.PartEntity ? search.PartsReadable : entity == SearchToyModule.SecretEntity && search.SecretsReadable;
                var q = QueryOf(sample.World, search);

                var answer = await books.SearchAsync(q, null, search.Limit, Readable);

                foreach (var (entity, hit) in answer.Groups.SelectMany(g => g.Hits.Select(h => (g.Entity, h))))
                {
                    Assert.True(Readable(entity), $"q='{q}' gave a hit of {entity}, which the reader may not read.");
                    Assert.StartsWith(Ctx.Company.Value.ToString("D") + ":", hit.Stream.Key, StringComparison.Ordinal);
                    Assert.Equal(hit.Stream, (await SearchScenarios.OpenAsync(books, entity, hit.Id))?.Stream);
                }

                var visible = new InMemoryKernel(new SearchToyModule());
                await using var visibleWorld = new InMemoryUnderTest(visible);
                await SaveAsync(visibleWorld, new World(search.PartsReadable ? sample.World.Parts : [], search.SecretsReadable ? sample.World.Secrets : [], [], []));
                Assert.Equal(Canon.Json(await SearchBooks.Of(visible).SearchAsync(q, null, search.Limit, Readable)), Canon.Json(answer));
            }
        }, iter: budget.Iterations, threads: budget.Threads);

    [Fact]
    public Task The_index_holds_exactly_the_specs_entries_and_at_most_three_runes_of_a_personal_term() =>
        Check.SampleAsync(CaseGen, async sample =>
        {
            // The "Personal data" invariant as the whole layout: each part's entries are the Model's, nothing more (no fourth
            // rune of an owner's name) and nothing twice.
            await using var kernel = await StartAsync(sample.World);
            var entries = await SearchScenarios.Books(kernel).EntriesAsync(SearchToyModule.PartEntity);

            foreach (var part in sample.World.Parts)
            {
                var stream = SearchToyModule.Part(Ctx.Company, part.Code);
                Assert.Equal(SearchOracle.Entries(TermsOf(part)), entries.Where(e => e.Stream == stream).Select(e => e.Entry).Order(StringComparer.Ordinal));
            }

            Assert.Equal(sample.World.Parts.Length, entries.Select(e => e.Stream).Distinct().Count());
        }, iter: budget.Iterations, threads: budget.Threads);
}

public sealed class InMemorySearchPropertyTests()
    : SearchPropertyTests(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 200, MaxLength: 10, Threads: Environment.ProcessorCount));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSearchPropertyTests(PostgresServer server)
    : SearchPropertyTests(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 5, MaxLength: 8, Threads: 1));
