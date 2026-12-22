using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>docs/specs/global-search.md (#122) GS1: what a search source may declare and what the catalog refuses.</summary>
public sealed class SearchDefinitionTests
{
    private const string Entity = SearchToyModule.PartEntity;

    private const string Category = SearchToyModule.PartCategory;

    /// <summary>A module of its own that registers whatever a case needs.</summary>
    private sealed class Extra(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }

    private static SearchDefinition PartSource(string entity = Entity, string category = Category, int version = 1) =>
        SearchDefinition.For<SearchPart>(entity, category, version, SearchToyModule.PartCard) with { PersonalTerms = true };

    private static string ProblemOf(params IModule[] modules) =>
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(modules)).Message;

    [Fact]
    public void GS1_a_catalog_builds_with_sources_whose_entity_is_a_record_read_on_the_same_category()
    {
        // [SCENARIO] GS1: both toy sources are registered, in registration order, with what they declare.
        var catalog = ModuleCatalog.Build([new SearchToyModule(version: 3, numberTitle: true)]);

        Assert.Equal(
            [(SearchToyModule.PartEntity, SearchToyModule.PartCategory, 3, true), (SearchToyModule.SecretEntity, SearchToyModule.SecretCategory, 1, false)],
            catalog.Searches.Select(s => (s.Entity, s.Category, s.Version, s.NumberTitle)));
    }

    [Fact]
    public void GS1_a_source_may_belong_to_another_module_than_the_record_read_whatever_the_order()
    {
        // [SCENARIO] GS1: only the entity and the category must agree; the check runs over the whole catalog, not while
        // the source's module registers.
        var catalog = ModuleCatalog.Build([new Extra("searches", b => b.Search(PartSource())), new SearchToyModule(withSearch: false)]);

        Assert.Equal(Entity, Assert.Single(catalog.Searches).Entity);
    }

    [Fact]
    public void GS1_an_entity_without_a_record_read_is_refused()
    {
        // [SCENARIO] GS1.
        var problem = ProblemOf(new SearchToyModule(withSearch: false), new Extra("searches", b => b.Search(PartSource(entity: "toy-ghost"))));

        Assert.Contains("toy-ghost", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void GS1_an_entity_whose_record_read_has_another_category_is_refused()
    {
        // [SCENARIO] GS1: toy-part's record read is on toy.part; a source for it over toy.secret is refused.
        var wrong = SearchDefinition.For<SearchSecret>(Entity, SearchToyModule.SecretCategory, 1, SearchToyModule.SecretCard);

        var problem = ProblemOf(new SearchToyModule(withSearch: false), new Extra("searches", b => b.Search(wrong)));

        Assert.Contains(Entity, problem, StringComparison.Ordinal);
        Assert.Contains(SearchToyModule.SecretCategory, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void GS1_a_second_source_for_one_entity_is_refused()
    {
        // [SCENARIO] GS1.
        var problem = ProblemOf(new SearchToyModule(), new Extra("searches", b => b.Search(PartSource(version: 2))));

        Assert.Contains(Entity, problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("search.toy-part")]
    [InlineData("search.anything")]
    public void GS1_a_module_list_index_named_like_a_search_index_is_refused(string name)
    {
        // [SCENARIO] GS1: the search. prefix is the kernel's, whether or not a source of that entity exists.
        var problem = ProblemOf(
            new SearchToyModule(withSearch: false),
            new Extra("squatter", b => b.ListIndex<SearchPart>(name, Category, (_, p) => [new ListIndexEntry("all", p.Code)])));

        Assert.Contains(name, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void GS1_a_module_list_index_whose_name_only_begins_with_the_letters_search_is_not_the_kernels()
    {
        // The reserved prefix is "search." with its dot: a module called "searching" keeps its own index names.
        var catalog = ModuleCatalog.Build(
        [
            new SearchToyModule(),
            new Extra("searching", b => b.ListIndex<SearchPart>("searching.parts", Category, (_, p) => [new ListIndexEntry("all", p.Code)])),
        ]);

        Assert.Equal(Category, catalog.ListIndexes["searching.parts"]);
    }

    [Theory]
    [InlineData("", Category, 1)]
    [InlineData(" ", Category, 1)]
    [InlineData("Toy Part", Category, 1)]
    [InlineData(Entity, "", 1)]
    [InlineData(Entity, " ", 1)]
    [InlineData(Entity, Category, 0)]
    [InlineData(Entity, Category, -1)]
    [InlineData(Entity, Category, 1000)]
    [InlineData(Entity, Category, 1001)]
    [InlineData(Entity, Category, int.MaxValue)]
    public void GS1_a_definition_refuses_a_malformed_entity_a_blank_category_and_a_version_outside_1_to_999(string entity, string category, int version) =>
        Assert.ThrowsAny<ArgumentException>(() => PartSource(entity, category, version));

    [Fact]
    public void GS1_the_highest_version_is_999()
    {
        // The index's version is LayoutVersion x 1000 + version: version 1000 of layout 1 would be version 0 of layout 2,
        // so 999 is the last one a source may have (the refusals above).
        Assert.Equal(999, PartSource(version: 999).Version);
        Assert.Equal(999, ModuleCatalog.Build([new SearchToyModule(version: 999)]).Searches[0].Version);
    }

    [Fact]
    public void Model_a_source_declares_its_personal_terms_and_does_not_unless_it_says_so()
    {
        // PersonalTerms is the source's own statement: false by default, also for a state type with sealed members.
        Assert.False(SearchDefinition.For<SearchPart>(Entity, Category, 1, SearchToyModule.PartCard).PersonalTerms);
        Assert.Equal(
            [(Entity, true), (SearchToyModule.SecretEntity, false)],
            ModuleCatalog.Build([new SearchToyModule()]).Searches.Select(s => (s.Entity, s.PersonalTerms)));
    }

    [Fact]
    public void GS1_a_definition_gives_the_card_of_a_state_and_null_for_a_state_that_is_not_searchable()
    {
        // The card is the module's function over the stream and the typed state; null means "not searchable" (Model).
        var stream = StreamId.For(Category, "c:P-1");
        var definition = SearchDefinition.For<SearchPart>(
            Entity, Category, 1, (s, p) => p.Code == "DRAFT" ? null : new SearchCard(p.Code, s.Key, [new(p.Name, SearchTermKind.Name)]));

        var card = definition.CardOf(stream, new SearchPart(Guid.NewGuid(), "P-1", "Puit plank", null, null));

        Assert.NotNull(card);
        Assert.Equal(("P-1", "c:P-1"), (card.Title, card.Detail));
        Assert.Equal([new SearchTerm("Puit plank", SearchTermKind.Name, Personal: false)], card.Terms);
        Assert.Null(definition.CardOf(stream, new SearchPart(Guid.NewGuid(), "DRAFT", "Puit plank", null, null)));
    }

    [Theory]
    [InlineData("acme", 0)]
    [InlineData("acme oü", 1)]
    [InlineData("kala zu", 1)]
    [InlineData("puit puidu puitmaja", 1)]
    [InlineData("mari@example.com", 2)]
    [InlineData("ee 100 000 001", 3)]
    [InlineData("kala uks aken laud tool sein", 4)]
    public void GS80_the_tests_count_the_later_groups_as_the_spec_does(string q, int groups) =>
        Assert.Equal(groups, SearchOracle.LaterGroups(q).Length); // the row bound's examples; the kit is the test's own

    [Fact]
    public void The_limits_and_codes_are_the_specs()
    {
        // The numbers the spec's scenarios are written against, and the stable error codes of GS22.
        Assert.Equal((500, 4), (GlobalSearch.WordBudget, GlobalSearch.WordGroups));
        Assert.Equal((1, 1000, 2, 100, 5, 20), (GlobalSearch.LayoutVersion, GlobalSearch.PersonalBudget, GlobalSearch.MinLength, GlobalSearch.MaxLength, GlobalSearch.DefaultLimit, GlobalSearch.MaxLimit));
        Assert.Equal(
            ("search.query-too-short", "search.query-too-long", "search.unknown-type"),
            (SearchErrorCodes.QueryTooShort, SearchErrorCodes.QueryTooLong, SearchErrorCodes.UnknownType));
    }
}
