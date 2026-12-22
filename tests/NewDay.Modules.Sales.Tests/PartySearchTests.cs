using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Modules.Sales.Tests.PartySearchBooks;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/global-search.md (#122), increment A: the customer and vendor sources over the spec's test data, on the
/// in-memory and the PostgreSQL kernel. The core over the toy records is in <c>SearchScenarios</c> (Kernel.Postgres).
/// </summary>
public sealed class PartySearchTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private const string PersonalCode = "48001010007";

    private const string PohjaBoth = "customer: Pohja Kala AS (prefix), Põhja Puit OÜ (prefix)";

    private Task<PartySearchBooks> StartAsync(string kernel, params IModule[] more) => PartySearchBooks.StartAsync(kernel, postgres, more);

    private async Task<PartySearchBooks> WithTestDataAsync(string kernel)
    {
        var books = await StartAsync(kernel);
        await books.GivenTestDataAsync();
        return books;
    }

    /// <summary>The pack without series C, so a test defines it with a prefix of its own.</summary>
    private static PackAs PackWithoutCustomerSeries() => new(PartyKit.EstonianPackWithout(SalesNumberSeries.Customer));

    private static SaveSearchParts Planks() => new(Id(), [new(Id(), "P-1", "Puit plank"), new(Id(), "P-10", "Puit plank"), new(Id(), "P-100", "Puit plank")]);

    // ---- The personal-data check (decision 3) -------------------------------------------------------------------------------

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS6_a_customer_whose_number_holds_letters_of_its_sealed_name_is_accepted_and_found(string kernel)
    {
        // [SCENARIO] GS6. customer.create draws the number from series C, so the series here has the prefix POHJAPUIT and
        // the customer gets POHJAPUIT1: its key holds the sealed window PUIT, and without decision 3 the command is refused.
        // Then a test command saves the same customer with the spec's number, POHJAPUIT itself.
        await using var books = await StartAsync(kernel, PackWithoutCustomerSeries());
        await books.GivenAsync(new DefineNumberSeries(Id(), SalesNumberSeries.Customer, "POHJAPUIT", 0, 0));

        var created = await books.ExecuteAsync(new SearchParty(C1.Id, C1.Name, Natural: false).AsCustomer());

        Assert.True(created.Committed && created.Succeeded, Json(created.Errors));
        Assert.Equal("customer: Põhja Puit OÜ (exact)", await books.Search.FindAsync("pohjapuit1"));
        Assert.Equal("customer: Põhja Puit OÜ (prefix)", await books.Search.FindAsync("pohjapuit"));

        var renumbered = await books.ExecuteAsync(new RenumberCustomer(Id(), C1.Id, "POHJAPUIT"));

        Assert.True(renumbered.Committed && renumbered.Succeeded, Json(renumbered.Errors));
        Assert.Equal("customer: Põhja Puit OÜ (exact)", await books.Search.FindAsync("pohjapuit"));
        Assert.Equal("", await books.Search.FindAsync("pohjapuit1"));
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS45_natural_persons_named_like_the_partition_labels_are_accepted_and_searchable(string kernel)
    {
        // [SCENARIO] GS45: Codes Starts and Words.
        await using var books = await StartAsync(kernel);
        var codes = new SearchParty(Guid.NewGuid(), "Codes Starts", Natural: true);
        var words = new SearchParty(Guid.NewGuid(), "Words", Natural: true);

        foreach (var party in new[] { codes, words })
        {
            var created = await books.ExecuteAsync(party.AsCustomer());
            Assert.True(created.Committed && created.Succeeded, Json(created.Errors));
        }

        Assert.Equal("customer: Codes Starts (prefix)", await books.Search.FindAsync("codes"));
        Assert.Equal("customer: Codes Starts (word)", await books.Search.FindAsync("starts"));
        Assert.Equal("customer: Words (prefix)", await books.Search.FindAsync("words"));
    }

    // ---- Matching and ranking --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS12_a_name_is_found_whatever_its_case_and_marks_in_the_Estonian_order(string kernel)
    {
        // [SCENARIO] GS12: pohja, PÕHJA and the decomposed põhja find both, Pohja before Põhja; hja starts no word.
        await using var books = await WithTestDataAsync(kernel);

        Assert.Equal(PohjaBoth, await books.Search.FindAsync("pohja"));
        Assert.Equal(PohjaBoth, await books.Search.FindAsync("PÕHJA"));
        Assert.Equal(PohjaBoth, await books.Search.FindAsync("po\u0303hja"));
        Assert.Equal("", await books.Search.FindAsync("hja"));
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS15_a_legal_persons_registration_and_vat_numbers_are_found_whole_and_by_their_start(string kernel)
    {
        // [SCENARIO] GS15: whole through the party number index, whose comparison key drops spaces; by the start through
        // the three-character group. The hit shows the customer's number and registration number as its detail.
        await using var books = await WithTestDataAsync(kernel);

        Assert.Equal("customer: Põhja Puit OÜ (exact)", await books.Search.FindAsync("10000001"));
        Assert.Equal("customer: Põhja Puit OÜ (exact)", await books.Search.FindAsync("EE100000001"));
        Assert.Equal("customer: Põhja Puit OÜ (exact)", await books.Search.FindAsync("ee 100 000 001"));
        Assert.Equal("customer: Põhja Puit OÜ (prefix)", await books.Search.FindAsync("1000000"));

        var hit = Assert.Single(Assert.Single((await books.Search.SearchAsync("10000001")).Groups).Hits);
        Assert.Equal(new SearchHitResult(Customer(C1), C1.Id.ToString("D"), "Põhja Puit OÜ", "C-0001 · 10000001", SearchMatch.Exact), hit);
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS16_a_natural_persons_code_is_found_and_stands_in_no_table_plain_or_hashed(string kernel)
    {
        // [SCENARIO] GS16.
        await using var books = await WithTestDataAsync(kernel);

        Assert.Equal("customer: Mari Maasikas (exact)", await books.Search.FindAsync(PersonalCode));
        Assert.Equal("customer: Mari Maasikas (prefix)", await books.Search.FindAsync("480"));
        Assert.Empty(await books.IndexedByRegistrationAsync(PersonalCode));

        if (books.Database is { } database)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PersonalCode)));
            var tables = await TextsAsync(
                database, "select format('%I.%I', table_schema, table_name) from information_schema.tables where table_type = 'BASE TABLE' and table_schema not in ('pg_catalog', 'information_schema') order by 1");
            Assert.Contains("public.list_index_entry", tables);
            foreach (var table in tables)
            {
                foreach (var needle in new[] { PersonalCode, hash })
                {
                    var rows = Assert.Single(await TextsAsync(database, $"select count(*) from {table} t where strpos(lower(t::text), lower(@n)) > 0", needle));
                    Assert.True(rows == "0", $"{rows} rows of {table} hold '{needle}'.");
                }
            }
        }
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS17_an_email_a_name_and_a_number_find_their_party(string kernel)
    {
        // [SCENARIO] GS17: @ and . split words, so example starts one; v-0001 is the vendor's own number.
        await using var books = await WithTestDataAsync(kernel);

        Assert.Equal("customer: Mari Maasikas (exact)", await books.Search.FindAsync("mari@example.com"));
        Assert.Equal("customer: Mari Maasikas (word)", await books.Search.FindAsync("example"));
        Assert.Equal("customer: Mari Maasikas (prefix)", await books.Search.FindAsync("mari"));
        Assert.Equal("vendor: Tarnija AS (prefix)", await books.Search.FindAsync("tarnija"));
        Assert.Equal("vendor: Tarnija AS (exact)", await books.Search.FindAsync("v-0001"));
        Assert.Equal("V-0001", Assert.Single(Assert.Single((await books.Search.SearchAsync("tarnija")).Groups).Hits).Detail);
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS19_the_whole_three_character_group_is_ranked_before_the_limit_cuts_it(string kernel)
    {
        // [SCENARIO] GS19: created in reverse, so neither the creation order nor the number gives the expected order.
        await using var books = await WithTestDataAsync(kernel);
        await books.GivenAsync([.. Enumerable.Range(1, 7).Reverse().Select(n => new SearchParty(Guid.NewGuid(), $"Acme {n}", Natural: false).AsCustomer())]);
        const string firstFive = "customer: Acme 1 (prefix), Acme 2 (prefix), Acme 3 (prefix), Acme 4 (prefix), Acme 5 (prefix)";
        const string all = firstFive + ", Acme 6 (prefix), Acme 7 (prefix), Acme OÜ (prefix)";

        Assert.Equal(firstFive + " +more", await books.Search.FindAsync("acme", "customer", 5));
        Assert.Equal(all, await books.Search.FindAsync("acme", "customer", 8));
        Assert.Equal(all, await books.Search.FindAsync("acme", "customer", 20));
    }

    [Fact]
    public async Task GS21_types_names_the_record_types_searched()
    {
        // [SCENARIO] GS21: a toy secret and a vendor match too, and are not named.
        await using var books = await WithTestDataAsync(Memory);
        await books.GivenAsync(Planks(), new SaveSearchSecrets(Id(), [new("SECRET-1", "Puit secret")]), new SearchParty(Guid.NewGuid(), "Puit Tarne AS", Natural: false).AsVendor());
        const string parts = "toy-part: P-1 (prefix), P-10 (prefix), P-100 (prefix)";

        Assert.Equal(parts + "\ncustomer: Põhja Puit OÜ (word)", await books.Search.FindAsync("puit", "customer,toy-part"));
        Assert.Equal(parts, await books.Search.FindAsync("puit", "toy-part"));
        Assert.Equal(parts, await books.Search.FindAsync("puit", "toy-part,toy-part"));
        Assert.Equal(
            parts + "\ntoy-secret: SECRET-1 (prefix)\nvendor: Puit Tarne AS (prefix)\ncustomer: Põhja Puit OÜ (word)",
            await books.Search.FindAsync("puit"));
    }

    // ---- Companies ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS30_a_search_finds_its_own_companys_customers_and_each_hit_opens_there(string kernel)
    {
        // [SCENARIO] GS30: both companies have a Põhja Puit OÜ; the ids tell them apart.
        await using var books = await WithTestDataAsync(kernel);

        var inA = Assert.Single((await books.Search.SearchAsync("pohja")).Groups).Hits;
        var inB = Assert.Single((await books.Search.SearchAsync("pohja", company: CompanyB)).Groups).Hits;

        Assert.Equal([Customer(C2), Customer(C1)], inA.Select(h => h.Stream));
        Assert.Equal([Customer(CustomerOfB, CompanyB)], inB.Select(h => h.Stream));
        var customers = books.Search.Catalog.RecordReads.Single(r => r.Entity == SalesReadNames.Customer);
        foreach (var (company, other, hits) in new[] { (Company, CompanyB, inA), (CompanyB, Company, inB) })
        {
            foreach (var hit in hits)
            {
                Assert.Equal(hit.Stream, (await customers.Read(books.Search.Scope(company), hit.Id, Ct))?.Stream);
                Assert.Null(await customers.Read(books.Search.Scope(other), hit.Id, Ct));
            }
        }
    }

    // ---- Personal data and erasure ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS40_the_indexes_hold_at_most_three_runes_of_a_personal_term(string kernel)
    {
        // [SCENARIO] GS40: every entry of both indexes, written out for C1 and by the Model's layout for the others. On
        // PostgreSQL the table itself is read, so an entry in a partition nobody reads would show too.
        await using var books = await WithTestDataAsync(kernel);

        Assert.Equal(
            ["codes:C-0001", "starts:100", "starts:C-0001", "starts:EE1", "starts:INF", "starts:POH", "words:0001", "words:EE", "words:OU", "words:POH", "words:PUI"],
            await books.Search.EntriesOfAsync("customer", Customer(C1)));
        foreach (var (party, number) in new[] { (C1, "C-0001"), (C2, "C-0002"), (C3, "C-0003"), (C4, "C-0004") })
        {
            Assert.Equal(SearchOracle.Entries(party.Record("customer", number).Terms), await books.Search.EntriesOfAsync("customer", Customer(party)));
        }

        var vendors = await books.Search.EntriesAsync("vendor");
        Assert.Equal(SearchOracle.Entries(V1.Record("vendor", "V-0001").Terms), vendors.Select(e => e.Entry).Order(StringComparer.Ordinal));

        if (books.Database is { } database)
        {
            var read = (await books.Search.EntriesAsync("customer")).Count + (await books.Search.EntriesAsync("customer", CompanyB)).Count + vendors.Count;
            var rows = await TextsAsync(database, "select index_name || ' ' || partition || ' ' || sort_key from list_index_entry where index_name in ('search.customer', 'search.vendor')");
            Assert.Equal(read, rows.Count);
        }
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS41_an_erased_customer_leaves_the_index_and_is_found_by_none_of_its_texts(string kernel)
    {
        // [SCENARIO] GS41: found by each text before, by none after the erasing commit, nor after a rebuild. The number
        // c-0003 is no personal text, but the card's title reads [erased], so it lists nowhere (decision 10).
        await using var books = await WithTestDataAsync(kernel);
        string[] texts = ["mari", "maa", PersonalCode, "mari@example.com", "c-0003", "480", "example"];
        foreach (var q in texts)
        {
            Assert.StartsWith("customer: Mari Maasikas", await books.Search.FindAsync(q), StringComparison.Ordinal);
        }

        var erased = await books.EraseCustomerAsync(C3);

        Assert.True(erased.Committed && erased.Succeeded, Json(erased.Errors));
        Assert.Empty(await books.Search.EntriesOfAsync("customer", Customer(C3)));
        await AssertGoneAsync(books.Search);
        await AssertGoneAsync(await books.RebuildAsync());
        Assert.Equal(PohjaBoth, await books.Search.FindAsync("pohja"));

        async Task AssertGoneAsync(SearchBooks search)
        {
            foreach (var q in texts.Append("erased").Append("[erased]"))
            {
                Assert.Equal("", await search.FindAsync(q));
            }
        }
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS43_a_renamed_customer_is_found_by_its_new_name_only_from_the_commit_on(string kernel)
    {
        // [SCENARIO] GS43. C1 is created here without its e-mail info@pohjapuit.ee: with it, pohja still matches C1 at the
        // word start POHJAPUIT of the address (as example does in GS17), which the spec's "only C2" does not account for.
        await using var books = await StartAsync(kernel);
        await books.GivenAsync(new SearchParty(C1.Id, C1.Name, C1.Registration, C1.Vat, null, false).AsCustomer(), C2.AsCustomer());
        Assert.Equal(PohjaBoth, await books.Search.FindAsync("pohja"));

        await books.GivenAsync(new UpdateCustomer(Id(), C1.Id, Name: "Lõuna Puit OÜ"));

        Assert.Equal("customer: Pohja Kala AS (prefix)", await books.Search.FindAsync("pohja"));
        Assert.Equal("customer: Lõuna Puit OÜ (prefix)", await books.Search.FindAsync("louna"));
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS44_a_customer_marked_a_natural_person_is_still_found_by_its_registration_number(string kernel)
    {
        // [SCENARIO] GS44: the party number index lets it go (PD77); the three-character group still finds it, exactly.
        await using var books = await WithTestDataAsync(kernel);
        Assert.Equal([C1.Id], await books.IndexedByRegistrationAsync("10000001"));

        await books.GivenAsync(new UpdateCustomer(Id(), C1.Id, NaturalPerson: Optional.Of(true)));

        Assert.Empty(await books.IndexedByRegistrationAsync("10000001"));
        Assert.Equal("customer: Põhja Puit OÜ (exact)", await books.Search.FindAsync("10000001"));
    }

    // ---- Commits, simulation, rebuilds -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS50_a_simulated_customer_is_not_found_and_a_created_one_is(string kernel)
    {
        // [SCENARIO] GS50.
        await using var books = await StartAsync(kernel);
        var create = new SearchParty(Guid.NewGuid(), "Zeta OÜ", Natural: false).AsCustomer();

        var simulated = await books.SimulateAsync(create);
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("", await books.Search.FindAsync("zeta"));

        await books.GivenAsync(create);
        Assert.Equal("customer: Zeta OÜ (prefix)", await books.Search.FindAsync("zeta"));
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS51_a_refused_plan_leaves_no_entry_of_the_customer_it_would_have_created(string kernel)
    {
        // [SCENARIO] GS51: the second step is refused, so the plan commits nothing.
        await using var books = await StartAsync(kernel);

        var result = await books.ExecuteAsync(new SearchParty(Guid.NewGuid(), "Zeta OÜ", Natural: false).AsCustomer(), new RefuseSearchToy(Id()));

        Assert.False(result.Committed);
        Assert.Equal(SearchToyModule.Refused, Assert.Single(result.Errors).Code);
        Assert.Equal("", await books.Search.FindAsync("zeta"));
        Assert.Empty(await books.Search.EntriesAsync("customer"));
    }

    [Fact]
    public async Task GS54_customers_and_vendors_saved_before_the_feature_are_indexed_when_the_server_starts()
    {
        // [SCENARIO] GS54 with the shipped sources: the database is put back to one that never had a search index.
        var clock = new TestClock(Start);
        var database = await postgres.CreateDatabaseAsync();
        var erasures = new InMemoryPersonalDataErasureLog();
        await using (var before = await OpenAsync(database, clock, erasures))
        {
            await before.GivenAsync(NewCompany(), ApplyPack());
            await before.GivenTestDataAsync();
        }

        await TextsAsync(database, "delete from list_index_entry where index_name like 'search.%'");
        await TextsAsync(database, "delete from list_index where name like 'search.%'");
        await using var after = await OpenAsync(database, clock, erasures);

        Assert.Equal(PohjaBoth, await after.Search.FindAsync("pohja"));
        Assert.Equal("vendor: Tarnija AS (exact)", await after.Search.FindAsync("v-0001"));
        Assert.Equal("customer: Mari Maasikas (exact)", await after.Search.FindAsync(PersonalCode));
        Assert.Equal(SearchOracle.Entries(C1.Record("customer", "C-0001").Terms), await after.Search.EntriesOfAsync("customer", Customer(C1)));
    }

    [Fact]
    public async Task GS55_two_customers_created_at_once_are_both_committed_and_found()
    {
        // [SCENARIO] GS55: the same three letters, so both commits write the same keys.
        await using var books = await StartAsync(Postgres);
        SearchParty[] parties = [new(Guid.NewGuid(), "Zeta Aed OÜ", Natural: false), new(Guid.NewGuid(), "Zeta Mets OÜ", Natural: false)];

        var results = await Task.WhenAll(parties.Select(p => Task.Run(() => books.ExecuteAsync(p.AsCustomer()), Ct)));

        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        Assert.Equal("customer: Zeta Aed OÜ (prefix), Zeta Mets OÜ (prefix)", await books.Search.FindAsync("zeta"));
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Postgres)]
    public async Task GS56_a_customer_whose_number_is_its_registration_number_is_listed_once_and_found_once(string kernel)
    {
        // [SCENARIO] GS56: series C with the prefix 1000000 gives the first customer the number 10000001.
        await using var books = await StartAsync(kernel, PackWithoutCustomerSeries());
        await books.GivenAsync(new DefineNumberSeries(Id(), SalesNumberSeries.Customer, "1000000", 0, 0));
        await books.GivenAsync(new SearchParty(C1.Id, "Tamm", "10000001", Natural: false).AsCustomer());

        await AssertListedOnceAsync(books.Search);
        await AssertListedOnceAsync(await books.RebuildAsync());

        static async Task AssertListedOnceAsync(SearchBooks search)
        {
            Assert.Equal(["codes:10000001", "starts:100", "starts:10000001", "starts:TAM"], await search.EntriesOfAsync("customer", Customer(C1)));
            var hit = Assert.Single(Assert.Single((await search.SearchAsync("10000001")).Groups).Hits);
            Assert.Equal((C1.Id.ToString("D"), SearchMatch.Exact, "10000001 · 10000001"), (hit.Id, hit.Match, hit.Detail));
        }
    }
}
