using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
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

    /// <summary>The search texts of GS12 to GS29 that belong to increment A.</summary>
    private static readonly string[] Searches =
    [
        "pohja", "hja", "puit", "10000001", "EE100000001", "ee 100 000 001", "1000000", "48001010007", "480", "mari@example.com", "example", "mari",
        "tarnija", "v-0001", "acme", "door", "zulu", "c-0", "p-1", "plank", "puit pl", "acme oü",
        "kala zulu", "kala zu", "kala puit zebra", "kala puitmaja", "kala puitmaja zulu", "kalamaja", "c-0007", "c-000", "c-0000", "c-1201",
        "kala uks aken laud tool sein",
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
        // [SCENARIO] GS80: per type at most 3 x 4 x (limit + 1) index rows (each brings its state), for a type that declares
        // personal terms also PersonalBudget and WordBudget for each different group of the later words, at most four; and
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
                foreach (var source in books.Catalog.Searches)
                {
                    var type = source.Entity;
                    var bound = Bound(source, q, limit);
                    counting.Reset();
                    await search.SearchAsync(q, type, limit);

                    var what = $"q='{q}' type={type} limit={limit}";
                    Assert.True(counting.IndexRows <= bound, $"{what} read {counting.IndexRows} index rows, more than {bound}.");
                    Assert.True(counting.GetCalls <= limit + 1 + 2, $"{what} opened {counting.GetCalls} states by key.");
                    Assert.True(counting.CategoryRows == 0, $"{what} listed {counting.CategoryRows} states of the category.");
                    most = Math.Max(most, counting.IndexRows);
                }
            }

            foreach (var q in Searches)
            {
                counting.Reset();
                await search.SearchAsync(q, null, limit);

                Assert.True(counting.IndexRows <= books.Catalog.Searches.Sum(s => Bound(s, q, limit)), $"q='{q}' over all types read {counting.IndexRows} index rows.");
                Assert.Equal(0, counting.CategoryRows);
            }
        }

        // The searches did meet groups larger than the budgets (2 000 names in ACM, 20 000 in OU), so the bound was tested.
        Assert.True(customers < 20_000 || most >= GlobalSearch.PersonalBudget + GlobalSearch.WordBudget, $"The largest search read only {most} rows.");

        // And the bound costs no hit of an open code, nor does the size of its group make a whole number say more (erratum 9).
        Assert.Equal("customer: Põhja 11 OÜ (exact)", await books.FindAsync("c-0011", "customer"));
    }

    private static int Bound(SearchDefinition source, string q, int limit) =>
        (3 * 4 * (limit + 1)) + (source.PersonalTerms ? GlobalSearch.PersonalBudget + (GlobalSearch.WordBudget * SearchOracle.LaterGroups(q).Length) : 0);

    private static Guid PartyId(int n) => new(n, 0, 0x4000, 0x80, 0, 0, 0, 0, 1, 0x22, 0);

    private static CustomerState CustomerNamed(int n, string name, bool natural) => new(
        PartyId(n), name, EstonianPostingGroups.Domestic, 14, null, null, null, 1, PartyVatTreatment.Domestic,
        Number: "C-" + n.ToString("D4", CultureInfo.InvariantCulture), NaturalPerson: natural);

    private static VendorState VendorNamed(int n, string name, bool natural) => new(
        PartyId(n), name, EstonianPostingGroups.Domestic, 14, null, null, null, [], null, 1, PartyVatTreatment.Domestic,
        Number: "V-" + n.ToString("D4", CultureInfo.InvariantCulture), NaturalPerson: natural);

    private static InMemoryKernel CompanyWithPack()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(PartySearchBooks.Modules()));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());
        return kernel;
    }

    [Fact]
    public async Task Model_a_customer_is_found_by_two_words_though_the_second_is_in_a_thousand_names()
    {
        // 1 200 customers named "... OÜ" and Acme OÜ. "acme oü" reads the group ACM only: Acme OÜ, no more, a few rows.
        var kernel = CompanyWithPack();
        for (var n = 1; n <= 1200; n++)
        {
            kernel.SeedRecord(SalesStreams.Customer(Company, PartyId(n)), CustomerNamed(n, $"Kala {N(n)} OÜ", natural: false));
        }

        kernel.SeedRecord(SalesStreams.Customer(Company, PartyId(1201)), CustomerNamed(1201, "Acme OÜ", natural: false));
        var books = SearchBooks.Of(kernel);
        var counting = new CountingStateStore(books.States);

        Assert.Equal("customer: Acme OÜ (prefix)", await books.Through(counting).FindAsync("acme oü", "customer"));

        Assert.InRange(counting.IndexRows, 1, 10);
        Assert.Equal("customer: Acme OÜ (prefix)", await books.FindAsync("acme oü"));
    }

    [Fact]
    public async Task Model_types_whose_reads_stopped_without_a_match_come_last_in_the_order_of_their_names()
    {
        // 1 200 customers, vendors and part owners share MAR and none is called Mart; one toy-secret is. The three empty
        // groups say more and follow the hit, by entity name (toy-part between the parties, not in registration order).
        var kernel = CompanyWithPack();
        for (var n = 1; n <= 1200; n++)
        {
            kernel.SeedRecord(SalesStreams.Customer(Company, PartyId(n)), CustomerNamed(n, $"Mari {N(n)}", natural: true));
            kernel.SeedRecord(PurchaseStreams.Vendor(Company, PartyId(n)), VendorNamed(n, $"Mari {N(n)}", natural: true));
        }

        foreach (var batch in Enumerable.Range(1, 1200).Chunk(600))
        {
            Given(kernel, TestContexts.Default, new SaveSearchParts(Id(), [.. batch.Select(n => new SearchPartInput(Guid.NewGuid(), "P-" + N(n), "Tamme uks", "Mari " + N(n)))]));
        }

        Given(kernel, TestContexts.Default, new SaveSearchSecrets(Id(), [new("S-1", "Suur mart")]));
        var books = SearchBooks.Of(kernel);

        Assert.Equal("toy-secret: S-1 (word)\ncustomer:  +more\ntoy-part:  +more\nvendor:  +more", await books.FindAsync("mart"));
        Assert.Equal("customer:  +more", await books.FindAsync("mart", "customer"));

        // zzz is read completely in every type, so there is no group at all.
        Assert.Equal("", await books.FindAsync("zzz"));
    }
}
