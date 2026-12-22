using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/global-search.md (#122) GS25 to GS29 with the spec's customers, in memory: three-character groups larger than
/// their budgets (errata 1 and 9). The same on PostgreSQL, over toy parts, is <c>SearchGroupScenarios</c> (Kernel.Postgres).
/// </summary>
public sealed class SearchGroupTests
{
    private const string Type = SalesReadNames.Customer;

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>Ids in the order of n: the first eight digits of the id are n.</summary>
    private static Guid PartyId(int n) => new(n, 0, 0x4000, 0x80, 0, 0, 0, 0, 1, 0x22, 0);

    /// <summary>Customers written as states: the entries come from the state alone, and 1 200 commands would only be slow.</summary>
    private static InMemoryKernel CompanyWith(IEnumerable<CustomerState> customers)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(PartySearchBooks.Modules()));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());
        foreach (var customer in customers)
        {
            kernel.SeedRecord(SalesStreams.Customer(Company, customer.CustomerId), customer);
        }

        return kernel;
    }

    private static CustomerState Customer(int n, string name, string? number = null, string? registration = null, string? email = null) => new(
        PartyId(n), name, EstonianPostingGroups.Domestic, 14, registration, null, null, 1, PartyVatTreatment.Domestic, Number: number, Email: email, NaturalPerson: false);

    private static SearchBooks BooksOf(Func<int, string> crowd, params string[] last) => SearchBooks.Of(CompanyWith(
        Enumerable.Range(1, 1200).Select(n => Customer(n, crowd(n))).Concat(last.Select((name, i) => Customer(1201 + i, name)))));

    [Fact]
    public async Task GS25_a_customer_in_a_large_first_group_is_found_by_its_other_word()
    {
        // [SCENARIO] GS25.
        var books = BooksOf(n => $"Kala {N(n)} OÜ", "Kala Zulu OÜ", "Kala Puit Zebra AS");

        Assert.Equal("customer: Kala Zulu OÜ (prefix)", await books.FindAsync("kala zulu", Type, 5));
        Assert.Equal("customer: Kala Zulu OÜ (prefix)", await books.FindAsync("kala zu", Type, 5));
        Assert.Equal("customer: Kala Puit Zebra AS (prefix)", await books.FindAsync("kala puit zebra", Type, 5));
    }

    [Fact]
    public async Task GS26_two_large_groups_say_more_and_a_third_word_finds_the_customer()
    {
        // [SCENARIO] GS26.
        var books = BooksOf(n => $"Kala {N(n)} Puit", "Kala Puitmaja", "Kala Puitmaja Zulu");

        Assert.Equal("customer:  +more", await books.FindAsync("kala puitmaja", Type));
        Assert.Equal("customer: Kala Puitmaja Zulu (prefix)", await books.FindAsync("kala puitmaja zulu", Type));
    }

    [Fact]
    public async Task GS27_a_one_word_name_in_a_large_group_says_more()
    {
        // [SCENARIO] GS27.
        var books = BooksOf(n => "Kala " + N(n), "Kalamaja");

        Assert.Equal("customer:  +more", await books.FindAsync("kalamaja", Type));
    }

    private static SearchBooks Numbered() =>
        SearchBooks.Of(CompanyWith(Enumerable.Range(1, 1200).Select(n => Customer(n, "Kala " + N(n), "C-" + n.ToString("D4", CultureInfo.InvariantCulture)))));

    [Fact]
    public async Task GS28_a_whole_party_number_does_not_say_more_because_its_group_is_large()
    {
        // [SCENARIO] GS28: 999 numbers start with C-0, and they are not all read.
        var books = Numbered();
        var counting = new CountingStateStore(books.States);
        var search = books.Through(counting);
        static string Kala(int count) => "customer: " + string.Join(", ", Enumerable.Range(1, count).Select(n => $"Kala {N(n)} (prefix)"));

        foreach (var (q, limit, expected) in new[] { ("c-0007", 5, "customer: Kala 7 (exact)"), ("c-0007", 20, "customer: Kala 7 (exact)"), ("c-000", 20, Kala(9)) })
        {
            counting.Reset();
            Assert.Equal((q, limit, expected), (q, limit, await search.FindAsync(q, Type, limit)));
            Assert.True(counting.IndexRows <= (3 * 4 * (limit + 1)) + 500, $"q='{q}' limit={limit} read {counting.IndexRows} index rows.");
        }

        Assert.Equal(Kala(5) + " +more", await search.FindAsync("c-000", Type, 5));
    }

    [Theory]
    [InlineData("c-0000")]
    [InlineData("c-1201")]
    public async Task GS29_a_party_number_that_does_not_exist_has_no_group(string q)
    {
        // [SCENARIO] GS29.
        Assert.Equal("", await Numbered().FindAsync(q, Type));
    }

    [Fact]
    public async Task Model_an_email_address_in_a_large_group_is_found_by_its_domain()
    {
        // Erratum 2: 1 200 addresses start with INF; the domain of one is its own, so ZEB is a finished group.
        var books = SearchBooks.Of(CompanyWith(
            [.. Enumerable.Range(1, 1200).Select(n => Customer(n, "Kala " + N(n), email: $"info{N(n)}@example.com")), Customer(1201, "Acme OÜ", email: "info@zebra.test")]));

        Assert.Equal("customer: Acme OÜ (exact)", await books.FindAsync("info@zebra.test", Type));
        Assert.Equal("customer:  +more", await books.FindAsync("info9999@example.com", Type));
    }

    [Fact]
    public async Task Model_a_registration_number_in_a_large_group_is_found_by_the_party_number_index_and_still_says_more()
    {
        // Erratum 1: a registration number is a personal term, so its group 100 has 1 200 personal entries, is not finished,
        // and may hide a natural person with the same number. The hit is there, and so is more.
        var kernel = CompanyWith(Enumerable.Range(1, 1200).Select(n => Customer(n, "Kala " + N(n), registration: N(10_000_000 + n))));
        Given(kernel, TestContexts.Default, new SearchParty(PartyId(1201), "Acme OÜ", "10009001", Natural: false).AsCustomer());
        var books = SearchBooks.Of(kernel);

        Assert.Equal("customer: Acme OÜ (exact) +more", await books.FindAsync("10009001", Type));
        Assert.Equal("customer:  +more", await books.FindAsync("10009002", Type));
    }
}
