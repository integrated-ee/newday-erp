using System.Globalization;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/global-search.md (#122) errata 1 and 9 on both kernels: three-character groups larger than their budgets,
/// read in pages. The crowd are toy parts whose owners' names (a personal term) share a group; the parts looked for have
/// codes that sort after the crowd's, so a read that runs out of rows has not seen them. GS25 to GS29 with the spec's own
/// customers are in <c>SearchGroupTests</c> (Sales).
/// </summary>
public abstract class SearchGroupScenarios(IKernelFactory factory)
{
    private const string Entity = SearchToyModule.PartEntity;

    /// <summary>One person owns every part: only the names matter here.</summary>
    private static readonly Guid Owner = new("00000000-0000-4000-8000-000000122c02");

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static SearchPartInput Part(string code, string owner) => new(Owner, code, "Tamme uks", owner);

    private static SaveSearchParts Save(params SearchPartInput[] parts) => new(Guid.NewGuid(), parts);

    /// <summary>The most index rows a search of toy-part may read (erratum 1).</summary>
    private static int Bound(string q, int limit) =>
        (3 * 4 * (limit + 1)) + GlobalSearch.PersonalBudget + (GlobalSearch.WordBudget * SearchOracle.LaterGroups(q).Length);

    /// <summary>A kernel with a crowd, then the parts Z-1, Z-2, ... owned by the names in <paramref name="last"/>.</summary>
    private async Task<(IKernelUnderTest Kernel, SearchBooks Books)> StartAsync(int count, Func<int, SearchPartInput> crowd, params string[] last)
    {
        var kernel = await factory.StartAsync(new SearchToyModule());
        foreach (var batch in Enumerable.Range(1, count).Chunk(600))
        {
            await kernel.GivenAsync(Save([.. batch.Select(crowd)]));
        }

        if (last.Length > 0)
        {
            await kernel.GivenAsync(Save([.. last.Select((name, i) => Part("Z-" + N(i + 1), name))]));
        }

        return (kernel, SearchScenarios.Books(kernel));
    }

    private static async Task AssertAsync(SearchBooks books, string q, string expected, int limit = GlobalSearch.DefaultLimit)
    {
        var counting = new CountingStateStore(books.States);

        var answer = await books.Through(counting).FindAsync(q, Entity, limit);

        Assert.True(expected == answer, $"q='{q}' limit={limit}: expected '{expected}', got '{answer}'");
        Assert.True(counting.IndexRows <= Bound(q, limit), $"q='{q}' limit={limit} read {counting.IndexRows} index rows, more than {Bound(q, limit)}.");
    }

    [Fact]
    public async Task GS25_a_name_in_a_large_first_group_is_found_by_a_later_word_that_few_names_have()
    {
        // [SCENARIO] GS25: KAL is not finished after 1 000 rows; ZUL, ZU and PUI are, so the answer is complete.
        var (kernel, books) = await StartAsync(1200, n => Part("P-" + N(n), $"Kala {N(n)} OÜ"), "Kala Zulu OÜ", "Kala Puit Zebra AS");
        await using var _ = kernel;

        await AssertAsync(books, "kala zulu", "toy-part: Z-1 (prefix)");
        await AssertAsync(books, "kala zu", "toy-part: Z-1 (prefix)");
        await AssertAsync(books, "kala puit zebra", "toy-part: Z-2 (prefix)");

        // A name that does not exist is answered as complete too: ZEB is finished and shows no "kala zebra".
        await AssertAsync(books, "kala zebra", "");
    }

    [Fact]
    public async Task GS26_when_every_group_is_large_the_answer_says_more_and_a_later_finished_group_completes_it()
    {
        // [SCENARIO] GS26: PUI holds 1 202 word entries, more than its 500; ZUL, after it, is finished.
        var (kernel, books) = await StartAsync(1200, n => Part("P-" + N(n), $"Kala {N(n)} Puit"), "Kala Puitmaja", "Kala Puitmaja Zulu");
        await using var _ = kernel;

        await AssertAsync(books, "kala puitmaja", "toy-part:  +more");
        await AssertAsync(books, "kala puitmaja zulu", "toy-part: Z-2 (prefix)");
    }

    [Fact]
    public async Task GS27_one_word_in_a_large_group_has_no_later_group_and_says_more()
    {
        // [SCENARIO] GS27: kalamaja reads what kal reads.
        var (kernel, books) = await StartAsync(1200, n => Part("P-" + N(n), "Kala " + N(n)), "Kalamaja");
        await using var _ = kernel;

        await AssertAsync(books, "kalamaja", "toy-part:  +more");
    }

    [Fact]
    public async Task GS28_an_open_code_is_complete_however_many_codes_share_its_group()
    {
        // [SCENARIO] GS28 and GS29, erratum 9, with 1 200 codes in the group C-0 (the spec's customers have 999, fewer than
        // the budget): the group's personal part is empty and the prefix reads end, so nothing was left unread, and the
        // group is not read to its end either.
        var (kernel, books) = await StartAsync(1200, n => Part("C-" + n.ToString("D5", CultureInfo.InvariantCulture), "Kala " + N(n)));
        await using var _ = kernel;
        var counting = new CountingStateStore(books.States);
        var search = books.Through(counting);

        foreach (var limit in new[] { 5, 20 })
        {
            foreach (var (q, expected) in new[] { ("c-00007", "toy-part: C-00007 (exact)"), ("c-00000", ""), ("c-01201", "") })
            {
                counting.Reset();
                Assert.Equal((q, expected), (q, await search.FindAsync(q, Entity, limit)));
                Assert.InRange(counting.IndexRows, 0, (3 * 4 * (limit + 1)) + 500);
            }
        }

        var nine = Enumerable.Range(1, 9).Select(n => $"C-0000{N(n)} (prefix)").ToArray();
        Assert.Equal("toy-part: " + string.Join(", ", nine), await books.FindAsync("c-0000", Entity, 20));
        Assert.Equal("toy-part: " + string.Join(", ", nine.Take(5)) + " +more", await books.FindAsync("c-0000", Entity, 5));
    }

    [Fact]
    public async Task Model_personal_entries_of_a_group_come_before_its_open_ones_and_are_all_read()
    {
        // Erratum 9, the other side: the group C-0 has open codes and one owner called "C-0777 Mari", whose key is C-0. A
        // read that skipped the group because the prefix reads ended would lose him and claim to be complete.
        var (kernel, books) = await StartAsync(1200, n => Part("C-" + n.ToString("D5", CultureInfo.InvariantCulture), "Kala " + N(n)), "C-0777 Mari");
        await using var _ = kernel;

        await AssertAsync(books, "c-0777", "toy-part: Z-1 (prefix)");
        await AssertAsync(books, "c-0777 m", "toy-part: Z-1 (prefix)");
    }

    [Fact]
    public async Task Model_at_most_four_later_groups_are_read_even_if_the_fifth_word_is_rare()
    {
        // Erratum 1: UKS, AKE, LAU and TOO hold 1 200 entries each. As the fifth, SEI is not read; as the fourth it is.
        var (kernel, books) = await StartAsync(
            1200, n => Part("P-" + N(n), $"Kala {N(n)} Uks Aken Laud Tool"), "Kala Uks Aken Laud Tool Sein", "Kala Uks Aken Laud Sein");
        await using var _ = kernel;
        var counting = new CountingStateStore(books.States);

        Assert.Equal("toy-part:  +more", await books.Through(counting).FindAsync("kala uks aken laud tool sein", Entity));

        // The first group's budget and each of the four's, none of them taken from another.
        Assert.InRange(counting.IndexRows, 1000 + (4 * 500), 1000 + (4 * 500) + (3 * 4 * 6));
        await AssertAsync(books, "kala uks aken laud sein", "toy-part: Z-2 (prefix)");
    }

    [Fact]
    public async Task Model_later_words_of_one_group_count_once()
    {
        // Five later words of the group PUI (three different words), then ZUL: the second group of the text, not the sixth.
        const string name = "Kala Puit Puidu Puitmaja Puit Puidu Zulu";
        var (kernel, books) = await StartAsync(1200, n => Part("P-" + N(n), $"Kala {N(n)} Puit"), name);
        await using var _ = kernel;

        await AssertAsync(books, name, "toy-part: Z-1 (prefix)");
        await AssertAsync(books, "kala puit puidu", "toy-part:  +more");
    }

    [Theory]
    [InlineData(499, "")]
    [InlineData(500, "toy-part:  +more")]
    public async Task Model_a_later_group_of_exactly_its_budget_is_not_known_to_have_ended(int inGroup, string expected)
    {
        // Erratum 1. KAL holds 1 200 entries, PUI as many as the case says; no owner is called "Kala Puit...".
        var (kernel, books) = await StartAsync(1200, n => Part("P-" + N(n), $"Kala {N(n)}{(n <= inGroup ? " Puit" : "")}"));
        await using var _ = kernel;

        await AssertAsync(books, "kala puit", expected);
    }

    [Theory]
    [InlineData(999, "")]
    [InlineData(1000, "toy-part:  +more")]
    public async Task Model_a_first_group_of_exactly_its_budget_counts_as_stopped(int inGroup, string expected)
    {
        // Erratum 2: "A read that ends exactly at its bound counts as stopped".
        var (kernel, books) = await StartAsync(inGroup, n => Part("P-" + N(n), "Mari " + N(n)));
        await using var _ = kernel;

        await AssertAsync(books, "mart", expected);
    }
}

public sealed class InMemorySearchGroupScenarios() : SearchGroupScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSearchGroupScenarios(PostgresServer server) : SearchGroupScenarios(new PostgresKernelFactory(server));
