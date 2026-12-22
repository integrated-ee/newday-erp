using System.Globalization;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/global-search.md (#122), increment A, over the toy record types on both kernels: the index and its
/// personal-data mask, matching and ranking, the readability predicate, simulation and replay. The scenarios of customers
/// and vendors are in <c>PartySearchTests</c> (Sales), the wire's in <c>SearchEndpointTests</c> (Contracts).
/// </summary>
public abstract class SearchScenarios(IKernelFactory factory)
{
    private const string PartEntity = SearchToyModule.PartEntity;

    private const string SecretEntity = SearchToyModule.SecretEntity;

    private static readonly CompanyId Company = Ctx.Company;

    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000122b1"));

    private static Guid Id() => Guid.NewGuid();

    private static SearchPartInput Part(string code, string name, string? owner = null, string? postalCode = null) => new(Id(), code, name, owner, postalCode);

    private static SaveSearchParts Parts(params SearchPartInput[] parts) => new(Id(), parts);

    private static SaveSearchSecrets Secrets(params SearchSecretInput[] secrets) => new(Id(), secrets);

    private static readonly SearchPartInput[] Planks = [Part("P-1", "Puit plank"), Part("P-10", "Puit plank"), Part("P-100", "Puit plank")];

    private static readonly Guid CrowdOwner = new("00000000-0000-4000-8000-000000122c01");

    private static bool NotSecrets(string entity) => entity != SecretEntity;

    internal static SearchBooks Books(IKernelUnderTest kernel) => kernel switch
    {
        InMemoryUnderTest memory => SearchBooks.Of(memory.Inner),
        PostgresUnderTest postgres => SearchBooks.Of(postgres.Inner),
        _ => throw new InvalidOperationException(),
    };

    private async Task<(IKernelUnderTest Kernel, SearchBooks Books)> StartAsync(params Command[] givens)
    {
        var kernel = await factory.StartAsync(new SearchToyModule());
        await kernel.GivenAsync(givens);
        return (kernel, Books(kernel));
    }

    // ---- The index and the personal-data check (decision 3) -------------------------------------------------------------

    [Fact]
    public async Task Model_the_entries_of_a_part_are_whole_open_terms_and_three_runes_of_the_personal_one()
    {
        // The index layout of the Model section, written out: codes holds the code, starts every term from its start,
        // words the text from each later word start; the owner's name appears as MAR and MAA only; the postal code, which
        // is no term, nowhere.
        var part = Part("P-7", "Tamme uks", "Mari Maasikas", "10111");
        var (kernel, books) = await StartAsync(Parts(part));
        await using var _ = kernel;

        Assert.Equal(
            ["codes:P-7", "starts:MAR", "starts:P-7", "starts:TAMME UKS", "words:7", "words:MAA", "words:UKS"],
            await books.EntriesOfAsync(PartEntity, SearchToyModule.Part(Company, "P-7")));
    }

    [Fact]
    public async Task GS6_a_code_holding_four_letters_of_the_sealed_name_is_accepted_and_found_exactly()
    {
        // [SCENARIO] GS6 on the toy part: code POHJAPUIT, sealed owner Põhja Puit OÜ. Without decision 3 the key
        // POHJAPUIT holds the sealed window PUIT and the commit is refused personal-data.in-list-index.
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        var result = await kernel.ExecuteAsync(Parts(Part("POHJAPUIT", "Tamme uks", "Põhja Puit OÜ")));

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal("toy-part: POHJAPUIT (exact)", await books.FindAsync("pohjapuit"));
    }

    [Fact]
    public async Task GS7_a_code_equal_to_the_sealed_postal_code_is_accepted_and_found_exactly()
    {
        // [SCENARIO] GS7: P-7 of the spec, code 10111 and personal postal code 10111 (a letterless text, compared whole).
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        var result = await kernel.ExecuteAsync(Parts(Part("10111", "Tamme uks", null, "10111")));

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal("toy-part: 10111 (exact)", await books.FindAsync("10111"));
    }

    [Fact]
    public async Task GS7_the_mask_is_for_search_indexes_only()
    {
        // Decision 3: "for search.* indexes only". The same state in a module's own list index is refused as before, so
        // the mask did not loosen the check everywhere.
        await using var kernel = await factory.StartAsync(new SearchToyModule(), new OpenPartListModule());

        var refused = await kernel.ExecuteAsync(Parts(Part("10111", "Tamme uks", null, "10111")));

        Assert.False(refused.Committed);
        Assert.Equal(PersonalDataErrorCodes.InListIndex, Assert.Single(refused.Errors).Code);
        Assert.Null(await kernel.StateAsync<SearchPart>(SearchToyModule.Part(Company, "10111")));
    }

    [Fact]
    public async Task GS8_a_card_that_declares_a_sealed_member_not_personal_is_not_caught_at_run_time()
    {
        // [SCENARIO] GS8: accepted, and the index then holds the sealed name whole. This is why GS3's sentinel sweep is
        // the guard (its run over this source fails: SearchSourceSentinelTests in the architecture tests).
        await using var kernel = await factory.StartAsync(new SearchToyModule(card: SearchToyModule.CardWithSealedTermDeclaredOpen));

        var result = await kernel.ExecuteAsync(Parts(Part("P-1", "Tamme uks", "Mari Maasikas")));

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Contains("starts:MARI MAASIKAS", await Books(kernel).EntriesOfAsync(PartEntity, SearchToyModule.Part(Company, "P-1")));
    }

    [Theory]
    [InlineData("Codes Starts")]
    [InlineData("Words")]
    [InlineData("Starts")]
    public async Task GS45_an_owner_named_like_a_partition_label_is_accepted_and_searchable(string owner)
    {
        // [SCENARIO] GS45 on the toy part: {company}|codes, |starts and |words are the kernel's labels, not the person's text.
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        var result = await kernel.ExecuteAsync(Parts(Part("P-1", "Tamme uks", owner)));

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal("toy-part: P-1 (prefix)", await books.FindAsync(owner));
    }

    [Fact]
    public async Task Model_three_characters_of_a_personal_term_are_three_runes()
    {
        // "Three characters means the first three runes (Unicode scalar values)": letters above U+FFFF are two UTF-16
        // units each, so a cut by char would keep one and a half of them. Gothic letters, which have no case or marks.
        const string owner = "\U00010330\U00010331\U00010332\U00010333\U00010334";
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        var result = await kernel.ExecuteAsync(Parts(Part("P-1", "Tamme uks", owner)));

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Contains("starts:\U00010330\U00010331\U00010332", await books.EntriesOfAsync(PartEntity, SearchToyModule.Part(Company, "P-1")));
        Assert.Equal("toy-part: P-1 (prefix)", await books.FindAsync("\U00010330\U00010331\U00010332\U00010333"));
        Assert.Equal("", await books.FindAsync("\U00010330\U00010331\U00010332\U00010334"));
    }

    [Fact]
    public async Task GS56_a_part_whose_code_and_name_are_equal_has_one_entry_per_partition_and_key_and_is_found_once()
    {
        // [SCENARIO] GS56, the part: DOOR and DOOR. A list index entry given twice is invalid (L8); the kernel drops it.
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        var result = await kernel.ExecuteAsync(Parts(Part("DOOR", "DOOR")));

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        await AssertDoorAsync(books);
        await AssertDoorAsync(await RebuiltAsync(kernel));

        static async Task AssertDoorAsync(SearchBooks books)
        {
            Assert.Equal(["codes:DOOR", "starts:DOOR"], await books.EntriesOfAsync(PartEntity, SearchToyModule.Part(Company, "DOOR")));
            Assert.Equal("toy-part: DOOR (exact)", await books.FindAsync("door"));
        }
    }

    // ---- Matching and ranking ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task GS60_the_exact_code_comes_first_then_the_prefixes_and_more_says_that_one_was_left_out()
    {
        // [SCENARIO] GS60, the core's answer: P-1 exact, P-10 prefix, P-100 left out at limit 2 and counted at limit 3.
        var (kernel, books) = await StartAsync(Parts(Planks));
        await using var _ = kernel;

        var answer = await books.SearchAsync("p-1", limit: 2);

        var group = Assert.Single(answer.Groups);
        Assert.Equal((PartEntity, true), (group.Entity, group.More));
        Assert.Equal(
            [
                new SearchHitResult(SearchToyModule.Part(Company, "P-1"), "P-1", "P-1", "Puit plank", SearchMatch.Exact),
                new SearchHitResult(SearchToyModule.Part(Company, "P-10"), "P-10", "P-10", "Puit plank", SearchMatch.Prefix),
            ],
            group.Hits);
        Assert.Equal("toy-part: P-1 (exact), P-10 (prefix), P-100 (prefix)", await books.FindAsync("p-1", limit: 3));
    }

    [Fact]
    public async Task Model_a_record_has_its_best_tier_and_a_text_inside_a_word_is_no_match()
    {
        // Tiers: exact is for a Code term only (a name equal to the search text is a prefix match); a word start inside a
        // term is word; LAN stands inside PLANK and matches nothing; the detail and title are not searched by themselves.
        var (kernel, books) = await StartAsync(Parts(Part("AB-12", "Plank"), Part("Plank-2", "Tamme uks"), Part("X9", "Suur plank")));
        await using var _ = kernel;

        Assert.Equal("toy-part: AB-12 (prefix), Plank-2 (prefix), X9 (word)", await books.FindAsync("plank"));
        Assert.Equal("toy-part: AB-12 (word)", await books.FindAsync("12"));
        Assert.Equal("", await books.FindAsync("lank"));
    }

    [Fact]
    public async Task Model_an_id_with_reserved_characters_is_the_one_the_record_read_takes()
    {
        // A hit's id is RecordLink.Of's: unescaped, without the company prefix; the record read opens it.
        var (kernel, books) = await StartAsync(Parts(Part("2026/P 1", "Puit plank")));
        await using var _ = kernel;

        var hit = Assert.Single(Assert.Single((await books.SearchAsync("2026/p")).Groups).Hits);

        Assert.Equal("2026/P 1", hit.Id);
        Assert.Equal(hit.Stream, (await OpenAsync(books, PartEntity, hit.Id))?.Stream);
    }

    [Fact]
    public async Task Model_document_numbers_are_ranked_in_number_order_only_when_the_source_says_so()
    {
        // NumberTitle: SI-9 before SI-10. Without it the title order is the company's collation (invariant here).
        Command given = Parts(Part("SI-10", "a"), Part("SI-9", "b"), Part("SI-100", "c"));
        await using (var numbers = await factory.StartAsync(new SearchToyModule(numberTitle: true)))
        {
            await numbers.GivenAsync(given);
            Assert.Equal("toy-part: SI-9 (prefix), SI-10 (prefix), SI-100 (prefix)", await Books(numbers).FindAsync("si-"));
        }

        await using var texts = await factory.StartAsync(new SearchToyModule());
        await texts.GivenAsync(given);
        Assert.Equal("toy-part: SI-10 (prefix), SI-100 (prefix), SI-9 (prefix)", await Books(texts).FindAsync("si-"));
    }

    [Fact]
    public async Task Model_equal_titles_are_ranked_by_the_record_id_in_ordinal_order()
    {
        // Ranking: tier, title, id (ordinal: capitals before small letters).
        await using var kernel = await factory.StartAsync(new SearchToyModule(card: (_, p) => new SearchCard("Same", p.Code, [new(p.Name, SearchTermKind.Name)])));
        await kernel.GivenAsync(Parts(Part("a-1", "Puit"), Part("C-1", "Puit"), Part("B-1", "Puit")));

        var hits = Assert.Single((await Books(kernel).SearchAsync("puit")).Groups).Hits;

        Assert.Equal(["B-1", "C-1", "a-1"], hits.Select(h => h.Id));
    }

    [Fact]
    public async Task Model_a_state_without_a_card_is_not_listed_and_leaves_the_index_when_it_loses_its_card()
    {
        // card null: the state is not searchable. A part renamed "draft" loses its entries in the commit of the change.
        await using var kernel = await factory.StartAsync(new SearchToyModule(card: (s, p) => p.Name == "draft" ? null : SearchToyModule.PartCard(s, p)));
        await kernel.GivenAsync(Parts(Part("P-1", "Puit plank"), Part("P-2", "draft")));
        var books = Books(kernel);
        Assert.Equal("toy-part: P-1 (prefix)", await books.FindAsync("p-"));

        await kernel.GivenAsync(Parts(Part("P-1", "draft")));

        Assert.Equal("", await books.FindAsync("p-"));
        Assert.Empty(await books.EntriesAsync(PartEntity));
    }

    [Fact]
    public async Task GS20_the_exact_code_is_first_among_two_thousand_names_that_start_with_the_search_text()
    {
        // [SCENARIO] GS20: D1..D2000 named Door 1..Door 2000 and a part DOOR: more rows than the budget, so only the read
        // of the codes partition can promise that DOOR comes first.
        await using var kernel = await factory.StartAsync(new SearchToyModule());
        foreach (var batch in Enumerable.Range(1, 2000).Chunk(500))
        {
            await kernel.GivenAsync(Parts([.. batch.Select(n => Part(Code("D", n), Code("Door ", n)))]));
        }

        await kernel.GivenAsync(Parts(Part("DOOR", "Tamme uks")));

        var group = Assert.Single((await Books(kernel).SearchAsync("door", types: PartEntity)).Groups);

        Assert.Equal(("DOOR", SearchMatch.Exact), (group.Hits[0].Title, group.Hits[0].Match));
        Assert.Equal([SearchMatch.Prefix, SearchMatch.Prefix, SearchMatch.Prefix, SearchMatch.Prefix], group.Hits.Skip(1).Select(h => h.Match));
        Assert.Equal(5, group.Hits.Select(h => h.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.True(group.More);
    }

    [Fact]
    public async Task Model_a_type_without_personal_terms_stops_after_a_bounded_read_and_says_more()
    {
        // toy-secret has no personal term: at most 4 x (limit + 1) index rows per partition, however many match.
        await using var kernel = await factory.StartAsync(new SearchToyModule());
        await kernel.GivenAsync(Secrets([.. Enumerable.Range(1, 400).Select(n => new SearchSecretInput(Code("S", n), Code("Puit secret ", n)))]));
        var books = Books(kernel);
        var counting = new CountingStateStore(books.States);

        var group = Assert.Single((await books.Through(counting).SearchAsync("puit", types: SecretEntity)).Groups);

        Assert.Equal((5, true), (group.Hits.Count, group.More));
        Assert.All(group.Hits, h => Assert.Equal(SearchMatch.Prefix, h.Match));
        Assert.InRange(counting.IndexRows, 6, 3 * 4 * 6);
        Assert.Equal(0, counting.CategoryRows);
    }

    /// <summary>
    /// Many parts, each with the owner a test gives it, in commands of 600. They share one subject: the reason of a command
    /// is sealed once for each person it touches, one seal inside the other, which 600 persons in one command do not survive.
    /// </summary>
    private static Command[] Crowd(int count, Func<int, SearchPartInput> part) =>
        [.. Enumerable.Range(1, count).Chunk(600).Select(batch => (Command)Parts([.. batch.Select(n => part(n) with { PartId = CrowdOwner })]))];

    [Fact]
    public async Task Model_the_three_character_read_uses_the_whole_search_text_not_each_later_word()
    {
        // More than PersonalBudget owners named "... OÜ". A match of "acme oü" starts with ACM, at the start of the name or
        // at a word start, so the group OU is not read: both parts are found, nothing was left unread, few rows were read.
        var (kernel, books) = await StartAsync(Crowd(1200, n => Part(Code("P-", n), "Tamme uks", Code("Kala ", n) + " OÜ")));
        await using var _ = kernel;
        await kernel.GivenAsync(Parts(Part("X-1", "Tamme uks", "Acme OÜ"), Part("X-2", "Tamme uks", "Suur Acme OÜ"), Part("X-3", "Tamme uks", "Acme AS")));
        var counting = new CountingStateStore(books.States);

        var answer = await books.Through(counting).FindAsync("acme oü", PartEntity);

        Assert.Equal("toy-part: X-1 (prefix), X-2 (word)", answer);
        Assert.InRange(counting.IndexRows, 2, 10);
    }

    [Fact]
    public async Task Model_a_type_whose_read_stopped_at_the_budget_without_a_match_says_more()
    {
        // 1 200 owners share MAR and none is called Mart. The read stops at PersonalBudget rows, so "nothing found" would
        // be a claim the search cannot make: the group is there, empty, with more.
        var (kernel, books) = await StartAsync(Crowd(1200, n => Part(Code("P-", n), "Tamme uks", Code("Mari ", n))));
        await using var _ = kernel;

        var group = Assert.Single((await books.SearchAsync("mart")).Groups);

        Assert.Equal((PartEntity, 0, true), (group.Entity, group.Hits.Count, group.More));

        // The same answer once more, named by type, at the highest limit and after a replay.
        Assert.Equal("toy-part:  +more", await books.FindAsync("mart", PartEntity, GlobalSearch.MaxLimit));
        Assert.Equal("toy-part:  +more", await (await RebuiltAsync(kernel)).FindAsync("mart"));
    }

    [Fact]
    public async Task Model_a_type_read_completely_without_a_match_is_left_out()
    {
        // The control: 900 owners share MAR, fewer than the budget, so every row was read and there is no group.
        var (kernel, books) = await StartAsync(Crowd(900, n => Part(Code("P-", n), "Tamme uks", Code("Mari ", n))));
        await using var _ = kernel;

        Assert.Equal("", await books.FindAsync("mart"));
        Assert.Equal("", await books.FindAsync("mart", PartEntity));
    }

    [Fact]
    public async Task Model_an_empty_group_comes_after_the_groups_with_hits()
    {
        // toy-part sorts before toy-secret by name; its group is empty, so it comes last.
        var (kernel, books) = await StartAsync(Crowd(1200, n => Part(Code("P-", n), "Tamme uks", Code("Mari ", n))));
        await using var _ = kernel;
        await kernel.GivenAsync(Secrets(new SearchSecretInput("S-1", "Suur mart")));

        Assert.Equal("toy-secret: S-1 (word)\ntoy-part:  +more", await books.FindAsync("mart"));
    }

    [Fact]
    public async Task GS34_a_type_the_reader_may_not_read_has_no_empty_group_either()
    {
        // [SCENARIO] GS34 for the empty group: the 1 200 owners are of a type the predicate refuses, so nothing hints at them.
        var (kernel, books) = await StartAsync(Crowd(1200, n => Part(Code("P-", n), "Tamme uks", Code("Mari ", n))));
        await using var _ = kernel;

        Assert.Equal("", await books.FindAsync("mart", readable: e => e != PartEntity));
    }

    [Fact]
    public async Task Model_a_type_that_declares_no_personal_terms_is_not_read_by_three_characters()
    {
        // The state has sealed members, but the source declares no personal terms. 1 200 codes share P-0:
        // the exact code is found with a few rows, and as all of its keys were read there is no more.
        await using var kernel = await factory.StartAsync(new SearchToyModule(card: SearchToyModule.OpenPartCard, personalTerms: false));
        await kernel.GivenAsync(Crowd(1200, n => Part("P-" + n.ToString("D5", CultureInfo.InvariantCulture), "Tamme uks", "Mari Maasikas")));
        var books = Books(kernel);
        var counting = new CountingStateStore(books.States);

        Assert.Equal("toy-part: P-00007 (exact)", await books.Through(counting).FindAsync("p-00007"));

        Assert.InRange(counting.IndexRows, 1, 6);
        Assert.Equal("", await books.FindAsync("p-09999"));
        Assert.Equal("", await books.FindAsync("mari"));
    }

    [Fact]
    public async Task GS57_a_personal_term_of_a_source_that_does_not_declare_them_is_refused_at_the_commit()
    {
        // [SCENARIO] GS57 with the fault a module can make: PersonalTerms false, and the card returns a personal term. The
        // search would never read that term's group, so the commit is refused as for any faulty card, simulated or not,
        // and the message does not hold the text. A part without an owner has no such term and is accepted.
        await using var kernel = await factory.StartAsync(new SearchToyModule(personalTerms: false));
        var wrong = Parts(Part("P-1", "Tamme uks", "Mari Maasikas"));

        var simulated = await kernel.SimulateAsync(wrong);
        var refused = await kernel.ExecuteAsync(wrong);

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal(PersonalDataErrorCodes.InListIndex, error.Code);
        Assert.Contains("search.toy-part", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("maasikas", Canon.Json(refused.Errors), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Canon.Json(refused.Errors), Canon.Json(simulated.Errors));
        Assert.Null(await kernel.StateAsync<SearchPart>(SearchToyModule.Part(Company, "P-1")));

        await kernel.GivenAsync(Parts(Part("P-2", "Tamme uks")));
        Assert.Equal("toy-part: P-2 (exact)", await Books(kernel).FindAsync("p-2"));
    }

    [Fact]
    public async Task Model_a_source_that_declares_personal_terms_may_return_none()
    {
        // The declaration says what the card may return, not what each state has.
        await using var kernel = await factory.StartAsync(new SearchToyModule(card: SearchToyModule.OpenPartCard, personalTerms: true));

        var result = await kernel.ExecuteAsync(Parts(Part("P-1", "Puit plank", "Mari Maasikas")));

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal("toy-part: P-1 (prefix)", await Books(kernel).FindAsync("puit"));
        Assert.Equal("", await Books(kernel).FindAsync("mari"));
    }

    [Fact]
    public async Task GS21_types_limits_the_search_and_a_type_named_twice_counts_once()
    {
        // [SCENARIO] GS21 over the toy types (with customers: PartySearchTests).
        var (kernel, books) = await StartAsync(Parts(Planks), Secrets(new SearchSecretInput("SECRET-1", "Puit secret")));
        await using var _ = kernel;
        const string parts = "toy-part: P-1 (prefix), P-10 (prefix), P-100 (prefix)";

        Assert.Equal(parts + "\ntoy-secret: SECRET-1 (prefix)", await books.FindAsync("puit"));
        Assert.Equal(parts, await books.FindAsync("puit", "toy-part"));
        Assert.Equal(parts, await books.FindAsync("puit", "toy-part,toy-part"));
        Assert.Equal(parts + "\ntoy-secret: SECRET-1 (prefix)", await books.FindAsync("puit", "toy-secret,toy-part"));
    }

    [Fact]
    public async Task Model_groups_are_ordered_by_their_best_hit_then_by_entity()
    {
        // toy-secret has the exact hit, so it comes before toy-part although its name sorts after.
        var (kernel, books) = await StartAsync(Parts(Part("P-1", "Puit plank")), Secrets(new SearchSecretInput("PUIT", "Muu")));
        await using var _ = kernel;

        Assert.Equal("toy-secret: PUIT (exact)\ntoy-part: P-1 (prefix)", await books.FindAsync("puit"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("p")]
    [InlineData(" p ")]
    [InlineData("o\u0303")]
    [InlineData("\U00010330")]
    public async Task GS22_fewer_than_two_runes_after_folding_are_refused_too_short(string q)
    {
        // [SCENARIO] GS22: blank, one rune, one letter with a separate mark (two chars, one rune once folded) and one
        // letter above U+FFFF (two chars, one rune).
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        var error = await books.RefusedAsync(q);

        Assert.Equal((SearchErrorCodes.QueryTooShort, "q"), (error.Code, error.Field));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("\U00010330")]
    public async Task GS22_a_hundred_runes_are_accepted_and_a_hundred_and_one_refused_too_long(string rune)
    {
        // [SCENARIO] GS22: counted in runes, so a hundred letters above U+FFFF (200 chars) are not too long.
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        Assert.Equal("", await books.FindAsync(string.Concat(Enumerable.Repeat(rune, 100))));
        var error = await books.RefusedAsync(string.Concat(Enumerable.Repeat(rune, 101)));

        Assert.Equal((SearchErrorCodes.QueryTooLong, "q"), (error.Code, error.Field));
    }

    [Fact]
    public async Task GS22_an_unknown_type_is_refused_and_the_message_lists_the_types_the_reader_may_search()
    {
        // [SCENARIO] GS22.
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        var error = await books.RefusedAsync("puit", "widget");

        Assert.Equal((SearchErrorCodes.UnknownType, "types"), (error.Code, error.Field));
        Assert.Contains(PartEntity, error.Message, StringComparison.Ordinal);
        Assert.Contains(SecretEntity, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GS24_streams_of_another_category_or_company_from_Exact_are_ignored_and_at_most_six_are_opened()
    {
        // [SCENARIO] GS24: the module's exact read answers a toy-secret, a part of company B and fifty parts of its own,
        // none of which matches by its terms; the foreign ones come first, so counting them in would show.
        static Task<IReadOnlyList<StreamId>> Exact(ReadScope scope, string q, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StreamId>>(ListKeys.SearchText(q) != "ZULU"
                ? []
                : [SearchToyModule.Secret(Company, "SECRET-1"), SearchToyModule.Part(CompanyB, "B-1"), .. Enumerable.Range(1, 50).Select(n => SearchToyModule.Part(Company, Code("X-", n)))]);

        await using var kernel = await factory.StartAsync(new SearchToyModule(exact: Exact));
        await kernel.GivenAsync(
            Parts([.. Enumerable.Range(1, 50).Select(n => Part(Code("X-", n), "Tamme uks"))]),
            Secrets(new SearchSecretInput("SECRET-1", "Muu")));
        await kernel.GivenAsync(Ctx with { Company = CompanyB }, Parts(Part("B-1", "Tamme uks")));
        var books = Books(kernel);
        var counting = new CountingStateStore(books.States);

        var group = Assert.Single((await books.Through(counting).SearchAsync("zulu", types: PartEntity)).Groups);

        Assert.Equal((5, true), (group.Hits.Count, group.More));
        Assert.All(group.Hits, h =>
        {
            Assert.Equal(SearchMatch.Exact, h.Match);
            Assert.StartsWith("X-", h.Id, StringComparison.Ordinal);
            Assert.Equal(SearchToyModule.Part(Company, h.Id), h.Stream);
        });
        Assert.InRange(counting.GetCalls, 5, 6);
        Assert.Equal((0, 0), (counting.CategoryRows, counting.IndexRows));
    }

    [Fact]
    public async Task GS24_when_Exact_answers_only_foreign_or_missing_streams_there_is_no_group()
    {
        // [SCENARIO] GS24: a stream of another category, another company, or that holds no state is no hit and no "more".
        static Task<IReadOnlyList<StreamId>> Exact(ReadScope scope, string q, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StreamId>>(
                [SearchToyModule.Secret(Company, "SECRET-1"), SearchToyModule.Part(CompanyB, "B-1"), SearchToyModule.Part(Company, "MISSING")]);

        await using var kernel = await factory.StartAsync(new SearchToyModule(exact: Exact));
        await kernel.GivenAsync(Secrets(new SearchSecretInput("SECRET-1", "Muu")));
        await kernel.GivenAsync(Ctx with { Company = CompanyB }, Parts(Part("B-1", "Tamme uks")));

        Assert.Equal("", await Books(kernel).FindAsync("zulu"));
    }

    // ---- Permissions and leaks -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task GS32_a_type_the_predicate_refuses_is_not_in_the_answer()
    {
        // [SCENARIO] GS32.
        var (kernel, books) = await StartAsync(Parts(Part("P-1", "Puit plank")), Secrets(new SearchSecretInput("SECRET-1", "Puit secret")));
        await using var _ = kernel;

        Assert.Equal("toy-part: P-1 (prefix)", await books.FindAsync("puit", readable: NotSecrets));
        Assert.Equal("toy-part: P-1 (prefix)\ntoy-secret: SECRET-1 (prefix)", await books.FindAsync("puit"));
    }

    [Fact]
    public async Task GS33_a_named_type_the_reader_may_not_read_is_refused_exactly_as_one_that_does_not_exist()
    {
        // [SCENARIO] GS33: the whole error is the same, but for nothing: not even the message tells which it was.
        var (kernel, books) = await StartAsync(Parts(Part("P-1", "Puit plank")), Secrets(new SearchSecretInput("SECRET-1", "Puit secret")));
        await using var _ = kernel;

        var unreadable = await books.RefusedAsync("puit", "toy-secret,toy-part", readable: NotSecrets);
        var unknown = await books.RefusedAsync("puit", "no-such-type,toy-part", readable: NotSecrets);

        Assert.Equal((SearchErrorCodes.UnknownType, "types"), (unreadable.Code, unreadable.Field));
        Assert.Equal(Canon.Json(unknown), Canon.Json(unreadable));
        Assert.Contains(PartEntity, unreadable.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretEntity, unreadable.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GS34_a_thousand_unreadable_records_do_not_change_a_byte_of_the_answer()
    {
        // [SCENARIO] GS34: world 1 has no toy-secret, world 2 a thousand; every limit, with and without types.
        var (kernel1, world1) = await StartAsync(Parts(Planks));
        await using var _ = kernel1;
        var (kernel2, world2) = await StartAsync(
            Parts(Planks), Secrets([.. Enumerable.Range(1, 1000).Select(n => new SearchSecretInput(Code("SECRET-", n), Code("Puit secret ", n)))]));
        await using var __ = kernel2;

        foreach (var types in new[] { null, PartEntity })
        {
            for (var limit = 1; limit <= GlobalSearch.MaxLimit; limit++)
            {
                var first = await world1.SearchAsync("puit", types, limit, NotSecrets);
                var second = await world2.SearchAsync("puit", types, limit, NotSecrets);

                Assert.Equal(Canon.Json(first), Canon.Json(second));
                var group = Assert.Single(first.Groups);
                Assert.Equal((PartEntity, Math.Min(limit, 3), limit < 3), (group.Entity, group.Hits.Count, group.More));
            }
        }

        Assert.Equal(
            Canon.Json(await world1.RefusedAsync("puit", "toy-secret", readable: NotSecrets)),
            Canon.Json(await world2.RefusedAsync("puit", "toy-secret", readable: NotSecrets)));
    }

    // ---- Commits, simulation, rebuilds ---------------------------------------------------------------------------------------

    [Fact]
    public async Task GS50_a_simulation_writes_no_entry_and_the_commit_does()
    {
        // [SCENARIO] GS50 on the toy part: nothing after simulate; found right after the commit (read your writes).
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;
        var command = Parts(Part("P-1", "Zeta plank"));

        var simulated = await kernel.SimulateAsync(command);
        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.Equal("", await books.FindAsync("zeta"));
        Assert.Empty(await books.EntriesAsync(PartEntity));

        await kernel.GivenAsync(command);
        Assert.Equal("toy-part: P-1 (prefix)", await books.FindAsync("zeta"));
    }

    [Fact]
    public async Task GS51_a_plan_refused_at_a_later_step_writes_no_entry()
    {
        // [SCENARIO] GS51 on the toy part.
        var (kernel, books) = await StartAsync();
        await using var _ = kernel;

        var result = await kernel.ExecuteAsync(Parts(Part("P-1", "Zeta plank")), new RefuseSearchToy(Id()));

        Assert.False(result.Committed);
        Assert.Equal(SearchToyModule.Refused, Assert.Single(result.Errors).Code);
        Assert.Equal("", await books.FindAsync("zeta"));
        Assert.Empty(await books.EntriesAsync(PartEntity));
    }

    [Fact]
    public async Task GS52_every_search_answers_the_same_after_a_replay()
    {
        // [SCENARIO] GS52: renamed, re-owned and foreign records behind it; the old name must not come back either.
        var (kernel, books) = await StartAsync(
            Parts(Planks),
            Parts(Part("P-1", "Zeta plank", "Mari Maasikas"), Part("POHJAPUIT", "Tamme uks", "Põhja Puit OÜ")),
            Secrets(new SearchSecretInput("SECRET-1", "Puit secret")));
        await using var _ = kernel;
        await kernel.GivenAsync(Ctx with { Company = CompanyB }, Parts(Part("P-1", "Puit plank")));
        string[] searches = ["puit", "p-1", "zeta", "mari", "maas", "pohja", "plank", "secret", "10"];

        var before = await AnswersAsync(books);
        var after = await AnswersAsync(await RebuiltAsync(kernel));

        Assert.Equal(before, after);
        Assert.Equal("toy-part: P-10 (prefix), P-100 (prefix), POHJAPUIT (word)\ntoy-secret: SECRET-1 (prefix)", before[0]);
        Assert.Equal("toy-part: P-1 (prefix)", before[3]);

        async Task<string[]> AnswersAsync(SearchBooks of)
        {
            var answers = new List<string>();
            foreach (var q in searches)
            {
                answers.Add(await of.FindAsync(q));
            }

            return [.. answers];
        }
    }

    internal static async Task<SearchBooks> RebuiltAsync(IKernelUnderTest kernel)
    {
        switch (kernel)
        {
            case InMemoryUnderTest memory:
                return SearchBooks.Of(memory.Inner.Replay());
            case PostgresUnderTest postgres:
                await postgres.Inner.RebuildProjectionsAsync(Ct);
                return SearchBooks.Of(postgres.Inner);
            default:
                throw new InvalidOperationException();
        }
    }

    internal static Task<RecordSnapshot?> OpenAsync(SearchBooks books, string entity, string id) =>
        books.Catalog.RecordReads.Single(r => r.Entity == entity).Read(books.Scope(), id, Ct);

    private static string Code(string prefix, int n) => prefix + n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>An ordinary list index over the toy parts, keyed by the code: checked as every list index is.</summary>
public sealed class OpenPartListModule : IModule
{
    public string Name => "open-parts";

    public void Register(IModuleBuilder builder) =>
        builder.ListIndex<SearchPart>("open-parts.by-code", SearchToyModule.PartCategory, (_, p) => [new ListIndexEntry("all", p.Code)]);
}

public sealed class InMemorySearchScenarios() : SearchScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSearchScenarios(PostgresServer server) : SearchScenarios(new PostgresKernelFactory(server));
