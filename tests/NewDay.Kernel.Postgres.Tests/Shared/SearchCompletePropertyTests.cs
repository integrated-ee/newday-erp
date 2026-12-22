using System.Globalization;
using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/global-search.md (#122), the invariant <i>Complete or said so</i>: in a world of any size a type with
/// <c>more</c> false has exactly the oracle's hits and a type without a group has no match. The worlds are a crowd of
/// about 0, 500, 1 000 or 1 200 parts whose owners share the groups of the search texts (the sizes of the two budgets
/// and one around them), and a few parts that sort before or after the crowd.
/// </summary>
public abstract class SearchCompletePropertyTests(IKernelFactory factory, PropertyBudget budget)
{
    private static readonly int[] Sizes = [0, 7, 499, 500, 501, 999, 1000, 1001, 1200];

    /// <summary>Few words in fewer groups: KAL three times, PUI twice.</summary>
    private static readonly string[] Words = ["Kala", "Kalamaja", "Kalad", "Puit", "Puitmaja", "Zulu", "Uks", "Aken", "Laud", "Tool", "Al"];

    private static readonly string[] OpenNames = ["Tamme uks", "Puit plank", "Kala võrk"];

    private static readonly Guid Owner = new("00000000-0000-4000-8000-000000122c03");

    private static readonly IComparer<string> InvariantTitles = Comparer<string>.Create((a, b) =>
        string.CompareOrdinal(a.ToUpperInvariant(), b.ToUpperInvariant()));

    private sealed record World(int Size, string[] Before, string[] After, string OpenName, string[][] Few, bool FewFirst, int Secrets);

    private sealed record Query(int Kind, string[] Words, int Pick, int Cut, int Limit);

    private static readonly Gen<World> WorldGen = Gen.Select(
        Gen.OneOf(Sizes), Gen.OneOf(Words).Array[1, 2], Gen.OneOf(Words).Array[0, 5], Gen.OneOf(OpenNames), Gen.OneOf(Words).Array[1, 6].Array[1, 5], Gen.Bool, Gen.Int[0, 30],
        (size, before, after, open, few, first, secrets) => new World(size, before, after, open, few, first, secrets));

    private static readonly Gen<Query> QueryGen = Gen.Select(
        Gen.Int[0, 5], Gen.OneOf(Words).Array[1, 6], Gen.Int[0, 1300], Gen.Int[0, 4], Gen.Int[1, 20],
        (kind, words, pick, cut, limit) => new Query(kind, words, pick, cut, limit));

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string Number(int n) => "C-" + n.ToString("D5", CultureInfo.InvariantCulture);

    private static SearchPartInput[] PartsOf(World world) =>
    [
        .. Enumerable.Range(1, world.Size).Select(n => new SearchPartInput(Owner, Number(n), world.OpenName, string.Join(' ', [.. world.Before, N(n), .. world.After]))),
        .. world.Few.Select((words, i) => new SearchPartInput(Owner, (world.FewFirst ? "A-" : "Z-") + N(i + 1), "Tamme uks", string.Join(' ', words))),
    ];

    /// <summary>One of the few owners (half of the queries), any words, a number that may exist, or the crowd's start and a word; the end cut off.</summary>
    private static string TextOf(World world, Query query)
    {
        var text = query.Kind switch
        {
            0 or 1 or 2 => string.Join(' ', world.Few[query.Pick % world.Few.Length]),
            3 => string.Join(' ', query.Words),
            4 => Number(query.Pick),
            _ => string.Join(' ', world.Before) + " " + query.Words[0],
        };
        return text.Length - query.Cut >= 3 ? text[..^query.Cut].TrimEnd() : text;
    }

    private static OracleRecord[] Records(SearchPartInput[] parts, SearchSecretInput[] secrets) =>
    [
        .. parts.Select(p => new OracleRecord(
            SearchToyModule.PartEntity, p.Code, p.Code, p.Name,
            [new(p.Code, SearchTermKind.Code), new(p.Name, SearchTermKind.Name), new(p.OwnerName!, SearchTermKind.Name, Personal: true)])),
        .. secrets.Select(s => new OracleRecord(
            SearchToyModule.SecretEntity, s.Code, s.Code, s.Name, [new(s.Code, SearchTermKind.Code), new(s.Name, SearchTermKind.Name)])),
    ];

    [Fact]
    public async Task Complete_or_said_so_in_a_world_of_any_size()
    {
        var complete = 0;
        var stopped = 0;
        await Check.SampleAsync(Gen.Select(WorldGen, QueryGen.Array[6, 10]), async sample =>
        {
            var (world, queries) = sample;
            var parts = PartsOf(world);
            var secrets = Enumerable.Range(1, world.Secrets).Select(n => new SearchSecretInput("S-" + N(n), string.Join(' ', world.Few[n % world.Few.Length]))).ToArray();
            await using var kernel = await factory.StartAsync(new SearchToyModule());
            foreach (var batch in parts.Chunk(600))
            {
                await kernel.GivenAsync(new SaveSearchParts(Guid.NewGuid(), batch));
            }

            if (secrets.Length > 0)
            {
                await kernel.GivenAsync(new SaveSearchSecrets(Guid.NewGuid(), secrets));
            }

            var records = Records(parts, secrets);
            var books = SearchScenarios.Books(kernel);
            var counting = new CountingStateStore(books.States);
            foreach (var query in queries)
            {
                var q = TextOf(world, query);
                foreach (var entity in new[] { SearchToyModule.PartEntity, SearchToyModule.SecretEntity })
                {
                    var of = records.Where(r => r.Entity == entity).ToArray();
                    var expected = SearchOracle.Groups(of, q, query.Limit, InvariantTitles);
                    counting.Reset();

                    var groups = (await books.Through(counting).SearchAsync(q, entity, query.Limit)).Groups;

                    var what = $"q='{q}' type={entity} limit={query.Limit} crowd={world.Size}";
                    var rows = (3 * 4 * (query.Limit + 1))
                        + (entity == SearchToyModule.PartEntity ? GlobalSearch.PersonalBudget + (GlobalSearch.WordBudget * SearchOracle.LaterGroups(q).Length) : 0);
                    Assert.True(counting.IndexRows <= rows, $"{what} read {counting.IndexRows} index rows, more than {rows}.");
                    if (groups.Count == 0)
                    {
                        Assert.True(expected.Length == 0, $"{what} has no group, but the oracle has\n{string.Join('\n', expected)}");
                        continue;
                    }

                    var group = Assert.Single(groups);
                    if (group.More)
                    {
                        // It said so: the hits may be a part of the oracle's, but each is a match with its own tier.
                        Interlocked.Increment(ref stopped);
                        Assert.True(group.Hits.Count <= query.Limit, what);
                        Assert.All(group.Hits, h => Assert.Equal((what, h.Id, SearchOracle.Match(of.Single(r => r.Id == h.Id), q)), (what, h.Id, h.Match)));
                    }
                    else
                    {
                        if (world.Size > GlobalSearch.PersonalBudget && entity == SearchToyModule.PartEntity)
                        {
                            Interlocked.Increment(ref complete);
                        }

                        Assert.True(expected.SequenceEqual([SearchLines.Full(group)]), $"{what}\nexpected\n{string.Join('\n', expected)}\nactual\n{SearchLines.Full(group)}");
                    }
                }
            }
        }, iter: budget.Iterations, threads: budget.Threads);

        // Both answers were met, so neither half of the property was idle (a handful of cases may miss one of them).
        Assert.True(budget.Iterations < 40 || (complete > 0 && stopped > 0), $"{complete} complete answers in a large world, {stopped} that say more.");
    }
}

public sealed class InMemorySearchCompletePropertyTests()
    : SearchCompletePropertyTests(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 60, MaxLength: 0, Threads: 2));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSearchCompletePropertyTests(PostgresServer server)
    : SearchCompletePropertyTests(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 4, MaxLength: 0, Threads: 1));
