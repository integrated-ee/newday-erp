using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Review findings on PR #736 (docs/specs/list-usability-2.md section 7, #327), no Docker: what a collated list index's
/// keys depend on is fingerprinted (M1); a collation key holding the separator is refused (m4); a decomposed name keeps
/// its three letters (m3); a cursor is bound to the order it was made in (m1); the kernel remembers a company's collation
/// only once the company is there (m6); in-process read scopes carry the company's collation (m2).
/// </summary>
public sealed class CollationReviewFindingTests
{
    private const string Items = "review.item";
    private const string Countries = "review.country";
    private const string ByName = "review.items-by-name";

    private static readonly CompanyId Company = TestContexts.Default.Company;

    private sealed record Item(string Name);

    private sealed record Country(string Code);

    [ContractName("review.save-item")]
    private sealed record SaveItem(Guid CommandId, string Key, string Name) : Command(CommandId);

    [ContractName("review.save-country")]
    private sealed record SaveCountry(Guid CommandId, string Code) : Command(CommandId);

    private static StreamId ItemStream(string key) => StreamId.For(Items, Company.Value.ToString("D") + ":" + key);

    private static StreamId CountryStream(CompanyId company) => StreamId.For(Countries, company.Value.ToString("D"));

    /// <summary>Items and a country record per company, and an index of items by name in the company's collation.</summary>
    private sealed class ItemsModule : IModule
    {
        public string Name => "review";

        public void Register(IModuleBuilder builder) => builder
            .Record<Item>(Items)
            .Record<Country>(Countries)
            .Handle<SaveItem>((c, _) => Decision.Save(ItemStream(c.Key), new Item(c.Name)))
            .Handle<SaveCountry>((c, _) => Decision.Save(CountryStream(Company), new Country(c.Code)))
            .ListIndex<Item>(ByName, 1, Items, (_, item, collation) => [new("all", ListKeys.Text(item.Name, collation))]);
    }

    /// <summary>A collation that marks its keys with its version: <c>{version}</c> then today's key.</summary>
    private sealed class Marked(int version, string name = "x-marked") : TextCollation(name, version)
    {
        public override string SortKey(string? text) => Version.ToString(System.Globalization.CultureInfo.InvariantCulture) + ListKeys.Text(text);
    }

    /// <summary>A collation whose keys hold the key separator, which no key may.</summary>
    private sealed class Broken() : TextCollation("x-broken")
    {
        public override string SortKey(string? text) => "A" + ListKeys.Separator + ListKeys.Text(text);
    }

    /// <summary>Answers the slot with <paramref name="collation"/> for a company whose country record is <c>XX</c>.</summary>
    private sealed class CollationModule(TextCollation collation, bool declares = true) : IModule
    {
        public string Name => "review.collation";

        public void Register(IModuleBuilder builder) => builder.Provide(
            TextCollations.Company,
            declares ? new DeclaringProvider(collation) : new Provider(collation));

        private class Provider(TextCollation collation) : IChainedProvider<CompanyCollationRequest, TextCollation>
        {
            public TextCollation Provide(CompanyCollationRequest request, TextCollation previous, IReadContext reads) =>
                reads.Use<Country, string?>(CountryStream(request.Company), c => c?.Code) == "XX" ? collation : previous;
        }

        private sealed class DeclaringProvider(TextCollation collation) : Provider(collation), ITextCollationSource
        {
            public IReadOnlyList<TextCollation> Collations { get; } = [collation];
        }
    }

    private static InMemoryKernel Kernel(params IModule[] modules) => new(ModuleCatalog.Build([new ItemsModule(), .. modules]));

    private static void Execute(InMemoryKernel kernel, Command command)
    {
        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(result.Committed, "Test setup must commit; got " + string.Join("; ", result.Errors.Select(e => e.Message)));
    }

    private static async Task<string[]> Keys(InMemoryKernel kernel) =>
        [.. (await kernel.ListIndexAsync(TestContexts.Default.Tenant, new ListIndexRead(ByName, "all", 100), TestContext.Current.CancellationToken)).Select(r => r.SortKey)];

    // ---- M1: the collation fingerprint ----------------------------------------------------------------

    [Fact]
    public void M1_the_collation_fingerprint_changes_with_the_collation_version_and_the_providers()
    {
        // Review M1: a pack that changes its collation (a new version) or a module that refines the slot later must
        // change what the PostgreSQL kernel records with each collated index, so the index is rebuilt.
        var none = ModuleCatalog.Build([new ItemsModule()]);
        var v1 = ModuleCatalog.Build([new ItemsModule(), new CollationModule(new Marked(1))]);
        var v2 = ModuleCatalog.Build([new ItemsModule(), new CollationModule(new Marked(2))]);
        var again = ModuleCatalog.Build([new ItemsModule(), new CollationModule(new Marked(1))]);
        var undeclared = ModuleCatalog.Build([new ItemsModule(), new CollationModule(new Marked(1), declares: false)]);

        Assert.Equal("", none.CollationFingerprint);
        Assert.Equal(v1.CollationFingerprint, again.CollationFingerprint);
        Assert.NotEqual(v1.CollationFingerprint, v2.CollationFingerprint);
        Assert.NotEqual("", undeclared.CollationFingerprint);
        Assert.NotEqual(v1.CollationFingerprint, undeclared.CollationFingerprint);
        Assert.Contains("x-marked@2", v2.CollationFingerprint, StringComparison.Ordinal);
        Assert.Equal(new HashSet<string>([ByName]), v1.CollatedListIndexes);
    }

    [Fact]
    public void M1_a_collation_has_version_1_unless_it_names_another()
    {
        Assert.Equal(1, TextCollation.Invariant.Version);
        Assert.Equal(3, new Marked(3).Version);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Marked(0));
    }

    // ---- m4: a collation key holding the separator -----------------------------------------------------

    [Fact]
    public void m4_a_collation_key_holding_the_key_separator_is_refused_as_an_invalid_index_key()
    {
        // Review m4: a key part with U+0001 would merge with the next part of a joined key; the plan is refused, not stored.
        var kernel = Kernel(new CollationModule(new Broken()));
        Execute(kernel, new SaveCountry(Guid.NewGuid(), "XX"));

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new SaveItem(Guid.NewGuid(), "k1", "Alpha")));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.InvalidIndexKey && e.Message.Contains("separator", StringComparison.Ordinal));
    }

    // ---- m3: decomposed names --------------------------------------------------------------------------

    [Fact]
    public void m3_a_decomposed_name_has_the_same_personal_key_as_the_composed_name()
    {
        // Review m3: "Põhja" typed as P, o, U+0303, h, j, a kept only "PÕ" (three UTF-16 units) before; now "PÕH".
        var composed = "Põhja Puit OÜ";
        var decomposed = composed.Normalize(System.Text.NormalizationForm.FormD);
        var collation = new Marked(1);

        Assert.Equal(ListKeys.PersonalText(composed, collation), ListKeys.PersonalText(decomposed, collation));
        Assert.Equal(ListKeys.PersonalText(composed), ListKeys.PersonalText(decomposed, TextCollation.Invariant));
        Assert.Equal("1PÕH", ListKeys.PersonalText(decomposed, collation));
    }

    // ---- m1: cursors bound to the order ----------------------------------------------------------------

    private sealed record NameRow(string Id, [property: Sortable] string Name);

    [Fact]
    public void m1_an_in_memory_cursor_made_in_one_collation_is_refused_in_another()
    {
        // Review m1: a cursor of one order read in another would skip or repeat rows; it is refused (FormatException,
        // the endpoints' invalid-cursor answer) instead.
        var kernel = Kernel();
        var invariant = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()) { Collation = TextCollation.Invariant };
        var marked = invariant with { Collation = new Marked(1) };
        NameRow[] rows = [new("1", "Õun"), new("2", "Aknad"), new("3", "Zoja")];
        var request = new QueryRequest(new Dictionary<string, string>(), null, 1) { Sort = new QuerySort("name", false) };

        var first = ListPaging.Page(marked, rows, request);

        Assert.NotNull(first.Next);
        Assert.Throws<FormatException>(() => ListPaging.Page(invariant, rows, request with { After = first.Next }));
        Assert.Single(ListPaging.Page(marked, rows, request with { After = first.Next }).Rows);

        // The invariant order keeps the cursors it made before #327: unset and invariant agree.
        var unset = invariant with { Collation = null };
        var plain = ListPaging.Page(unset, rows, request);
        Assert.Single(ListPaging.Page(invariant, rows, request with { After = plain.Next }).Rows);
    }

    // ---- m6: the kernel remembers a company's collation only once the company is there -----------------

    [Fact]
    public async Task m6_the_kernel_remembers_a_company_collation_only_after_the_streams_its_providers_read_exist()
    {
        // Review m6: the kernel asks the slot once per company, but an answer given before the company's country was
        // recorded (invariant) must not stick: items saved afterwards are keyed in the company's collation.
        var kernel = Kernel(new CollationModule(new Marked(1)));
        Execute(kernel, new SaveItem(Guid.NewGuid(), "k1", "Beta"));
        Execute(kernel, new SaveCountry(Guid.NewGuid(), "XX"));
        Execute(kernel, new SaveItem(Guid.NewGuid(), "k2", "Alpha"));

        Assert.Equal(["1ALPHA", "BETA"], await Keys(kernel));
    }

    [Fact]
    public async Task m6_a_replay_keys_every_item_as_the_kernel_did()
    {
        // Review M1/m6: replay ≠ state was the finding; the replay folds the log in order, so the same answer per item.
        var kernel = Kernel(new CollationModule(new Marked(1)));
        Execute(kernel, new SaveCountry(Guid.NewGuid(), "XX"));
        Execute(kernel, new SaveItem(Guid.NewGuid(), "k1", "Beta"));
        Execute(kernel, new SaveItem(Guid.NewGuid(), "k2", "Alpha"));

        Assert.Equal(await Keys(kernel), await Keys(kernel.Replay()));
        Assert.Equal(["1ALPHA", "1BETA"], await Keys(kernel));
    }

    [Fact]
    public void Rereview_a_collation_read_only_from_a_commits_own_rows_is_not_remembered()
    {
        // Re-review of #736: at a commit the PostgreSQL kernel asks over the commit's rows on the committed view. A company
        // whose country exists only in those rows must not be remembered: the commit may roll back and the id be used
        // again with another country.
        var catalog = ModuleCatalog.Build([new ItemsModule(), new CollationModule(new Marked(1))]);
        var cache = new CompanyCollationCache(catalog);
        var empty = new RowsStateView([], null);
        var commit = new RowsStateView([(CountryStream(Company), 1L, new Country("XX"))], empty);

        Assert.Equal("x-marked", cache.For(commit, empty)(ItemStream("k1")).Name);
        Assert.Equal("invariant", cache.For(empty)(ItemStream("k1")).Name);

        // Once committed, the answer is remembered: later asks need no state at all.
        var committed = new RowsStateView([(CountryStream(Company), 1L, new Country("XX"))], null);
        Assert.Equal("x-marked", cache.For(commit, committed)(ItemStream("k1")).Name);
        Assert.Equal("x-marked", cache.For(empty)(ItemStream("k1")).Name);
    }

    // ---- m2: in-process read scopes ------------------------------------------------------------------

    [Fact]
    public void m2_the_paged_read_probe_scope_carries_the_company_collation()
    {
        // Review m2: scopes built in process left the collation unset, so their in-memory lists sorted invariant.
        var kernel = Kernel(new CollationModule(new Marked(1)));
        Execute(kernel, new SaveCountry(Guid.NewGuid(), "XX"));

        var scope = PagedReadProbe.Scope(kernel, kernel);

        Assert.Equal("x-marked", scope.Collation?.Name);
    }
}
