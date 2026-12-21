using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/global-search.md (#122) GS80, the CI gate on cost: a search reads a bounded number of index rows and states
/// per type, however many records the company has. In memory, behind a <see cref="CountingStateStore"/>.
/// </summary>
public sealed class SearchReadBoundTests
{
    /// <summary>Ten first words, so twenty thousand customers share ten three-character groups.</summary>
    private static readonly string[] FirstWords = ["Acme", "Põhja", "Puit", "Mari", "Tarne", "Kala", "Saar", "Õun", "Lõuna", "Example"];

    /// <summary>The search texts of GS12 to GS24 that belong to increment A.</summary>
    private static readonly string[] Searches =
    [
        "pohja", "hja", "puit", "10000001", "EE100000001", "ee 100 000 001", "1000000", "48001010007", "480", "mari@example.com", "example", "mari",
        "tarnija", "v-0001", "acme", "door", "zulu", "c-0", "p-1", "plank", "puit pl",
    ];

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static SearchBooks BooksOf(int customers, int parts)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(PartySearchBooks.Modules()));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());
        for (var n = 1; n <= customers; n++)
        {
            // Written as states: the commands' own cost is not under test here, and the entries come from the state alone.
            var id = new Guid(n, 0, 0x4000, 0x80, 0, 0, 0, 0, 1, 0x22, 0);
            var natural = n % 2 == 0;
            kernel.SeedRecord(
                SalesStreams.Customer(Company, id),
                new CustomerState(
                    id, $"{FirstWords[n % FirstWords.Length]} {N(n)} OÜ", EstonianPostingGroups.Domestic, 14, N(10_000_000 + n), "EE" + N(100_000_000 + n), null, 1,
                    PartyVatTreatment.Domestic, Number: "C-" + n.ToString("D4", CultureInfo.InvariantCulture), Email: $"info{N(n)}@example.com", NaturalPerson: natural));
        }

        foreach (var batch in Enumerable.Range(1, parts).Chunk(1000))
        {
            Given(kernel, TestContexts.Default, new SaveSearchParts(Id(), [.. batch.Select(n => new SearchPartInput(Guid.NewGuid(), "P-" + N(n), "Puit plank " + N(n), n % 5 == 0 ? "Mari Maasikas" : null))]));
        }

        return SearchBooks.Of(kernel);
    }

    [Theory]
    [InlineData(2_000, 5_000)]
    [InlineData(20_000, 50_000)]
    public async Task GS80_a_search_reads_a_bounded_number_of_rows_however_many_records_there_are(int customers, int parts)
    {
        // [SCENARIO] GS80: per type at most 3 x 4 x (limit + 1) + PersonalBudget index rows (each row brings its state) and
        // limit + 1 streams found by Exact. The party number index's own two rows (registration and VAT number) are read by
        // key besides those streams, so they are allowed on top. No read lists a whole category.
        var books = BooksOf(customers, parts);
        var counting = new CountingStateStore(books.States);
        var search = books.Through(counting);
        var most = 0;
        foreach (var limit in new[] { 5, 20 })
        {
            foreach (var q in Searches)
            {
                foreach (var type in books.Catalog.Searches.Select(s => s.Entity))
                {
                    counting.Reset();
                    await search.SearchAsync(q, type, limit);

                    var what = $"q='{q}' type={type} limit={limit}";
                    Assert.True(counting.IndexRows <= (3 * 4 * (limit + 1)) + GlobalSearch.PersonalBudget, $"{what} read {counting.IndexRows} index rows.");
                    Assert.True(counting.GetCalls <= limit + 1 + 2, $"{what} opened {counting.GetCalls} states by key.");
                    Assert.True(counting.CategoryRows == 0, $"{what} listed {counting.CategoryRows} states of the category.");
                    most = Math.Max(most, counting.IndexRows);
                }
            }

            foreach (var q in Searches)
            {
                counting.Reset();
                await search.SearchAsync(q, null, limit);

                var types = books.Catalog.Searches.Count;
                Assert.True(counting.IndexRows <= types * ((3 * 4 * (limit + 1)) + GlobalSearch.PersonalBudget), $"q='{q}' over all types read {counting.IndexRows} index rows.");
                Assert.Equal(0, counting.CategoryRows);
            }
        }

        // The searches did meet groups larger than the budget (20 000 customers), so the bound was tested, not idle.
        Assert.True(customers < 20_000 || most > GlobalSearch.PersonalBudget / 2, $"The largest search read only {most} rows.");

        // And the bound costs no exact hit of an open code, though thousands of numbers share its first three runes.
        Assert.StartsWith("customer: Põhja 11 OÜ (exact)", await books.FindAsync("c-0011", "customer"), StringComparison.Ordinal);
    }
}
