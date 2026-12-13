using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE.Tests;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/list-usability-2.md section 7 (#327) for the sales lists, in memory: company EE with the Estonian pack, so
/// the company's collation is the Estonian alphabet. LV94 customers by name, LV95 invoices by customer, LV98
/// accent-insensitive search on the list, the lookup and the invoice list, LV99 the order is the slot's (replaceable),
/// LV100 the order is total and deterministic (property). Customer names are personal data: a key keeps their first
/// three characters (personal-data decision 3), so the order is the collated prefix, then the id.
/// </summary>
public sealed class LanguageAwareListTests
{
    /// <summary>The examples of section 7 with fixed ids (ascending in the list's order, so no tie hides a wrong key).</summary>
    private static readonly (Guid Id, string Name)[] Examples =
    [
        (Fixed(1), "Aknad AS"), (Fixed(2), "Saar OÜ"), (Fixed(3), "Šokolaad OÜ"), (Fixed(4), "Zoja AS"), (Fixed(5), "Žanr OÜ"),
        (Fixed(6), "Tamm AS"), (Fixed(7), "Vaher OÜ"), (Fixed(8), "Õun AS"), (Fixed(9), "Ära OÜ"), (Fixed(10), "Ööbik AS"),
        (Fixed(11), "Ülle OÜ"), (Fixed(12), "Xenia AS"), (Fixed(13), "Yoga OÜ"),
    ];

    /// <summary>LV94: the examples in the Estonian alphabet.</summary>
    private static readonly string[] EstonianOrder =
        ["Aknad AS", "Saar OÜ", "Šokolaad OÜ", "Zoja AS", "Žanr OÜ", "Tamm AS", "Vaher OÜ", "Õun AS", "Ära OÜ", "Ööbik AS", "Ülle OÜ", "Xenia AS", "Yoga OÜ"];

    private static readonly Guid PuitId = Fixed(20);

    private static readonly Guid PohjaKalaId = Fixed(21);

    private static Guid Fixed(int n) => new(FormattableString.Invariant($"00000000-0000-4000-8000-{327_000 + n:D12}"));

    private static Guid IdOf(string name) => Examples.Single(e => e.Name == name).Id;

    private static Command[] ExampleCustomers() => [.. Examples.Select(e => (Command)NewCustomer(e.Id, name: e.Name))];

    private static async Task<string[]> CustomerNames(InMemoryKernel kernel, QueryRequest request) =>
        [.. (await ListReads.AllAsync<CustomerListRow>(kernel, SalesReadNames.CustomerList, request)).Select(r => r.Name)];

    private static async Task<string[]> InvoiceNumbers(InMemoryKernel kernel, QueryRequest request) =>
        [.. (await ListReads.AllAsync<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, request)).Select(r => r.Number)];

    // ---- LV94, LV95 order -------------------------------------------------------------------------------------------

    [Fact]
    public async Task LV94_customers_sort_by_name_in_the_Estonian_alphabet_by_default_and_by_name()
    {
        // [SCENARIO] LV94: Š, Z, Ž between S and T; Õ, Ä, Ö, Ü between W and X. Today's ordinal order would put Xenia,
        // Yoga, Zoja before Ära and Šokolaad, Žanr last.
        var kernel = NewKernel(null, ExampleCustomers());

        Assert.Equal(EstonianOrder, await CustomerNames(kernel, ListReads.Request(2)));
        Assert.Equal(EstonianOrder, await CustomerNames(kernel, ListReads.Request(2, sort: "name")));
        Assert.Equal(EstonianOrder, await CustomerNames(kernel, ListReads.Request(100, sort: "name")));
        Assert.Equal(EstonianOrder.Reverse(), await CustomerNames(kernel, ListReads.Request(2, sort: "-name")));
    }

    [Fact]
    public async Task LV95_invoices_sort_by_customer_in_the_Estonian_alphabet_then_number()
    {
        // [SCENARIO] LV95: SI-1 Õun, SI-2 Zoja, SI-3 Tamm, SI-4 Õun, SI-5 Šokolaad -> Šokolaad, Zoja, Tamm, Õun (SI-1, SI-4).
        var kernel = NewKernel(
            null,
            [
                .. ExampleCustomers(),
                new PostSalesInvoice(Id(), IdOf("Õun AS"), Nov5, [Line(1m, 10m)]),
                new PostSalesInvoice(Id(), IdOf("Zoja AS"), Nov5, [Line(1m, 20m)]),
                new PostSalesInvoice(Id(), IdOf("Tamm AS"), Nov5, [Line(1m, 30m)]),
                new PostSalesInvoice(Id(), IdOf("Õun AS"), Nov5, [Line(1m, 40m)]),
                new PostSalesInvoice(Id(), IdOf("Šokolaad OÜ"), Nov5, [Line(1m, 50m)]),
            ]);

        var ascending = await InvoiceNumbers(kernel, ListReads.Request(2, sort: "customerName"));

        Assert.Equal(["SI-5", "SI-2", "SI-3", "SI-1", "SI-4"], ascending);
        Assert.Equal(ascending.Reverse(), await InvoiceNumbers(kernel, ListReads.Request(2, sort: "-customerName")));
    }

    // ---- LV98 accent-insensitive search -----------------------------------------------------------------------------

    private static InMemoryKernel SearchKernel() =>
        NewKernel(
            null,
            [
                .. ExampleCustomers(),
                NewCustomer(PuitId, name: "Põhja Puit OÜ"),
                NewCustomer(PohjaKalaId, name: "Pohja Kala AS"),
                new PostSalesInvoice(Id(), PuitId, Nov5, [Line(1m, 10m)]),
                new PostSalesInvoice(Id(), IdOf("Tamm AS"), Nov5, [Line(1m, 10m)]),
            ]);

    [Fact]
    public async Task LV98_the_customer_list_searches_accent_insensitively_by_word_start_in_the_list_order()
    {
        // [SCENARIO] LV98: pohja and PÕHJA find both (POH before PÕH: O before Õ); sokolaad finds Šokolaad; ou finds every
        // OÜ and Õun AS (its word ÕUN folds to OUN), in the Estonian order; hja is inside a word.
        var kernel = SearchKernel();
        string[] pohja = ["Pohja Kala AS", "Põhja Puit OÜ"];

        Assert.Equal(pohja, await CustomerNames(kernel, ListReads.Request(10, q: "pohja")));
        Assert.Equal(pohja, await CustomerNames(kernel, ListReads.Request(10, q: "PÕHJA")));
        Assert.Equal(["Šokolaad OÜ"], await CustomerNames(kernel, ListReads.Request(10, q: "sokolaad")));
        Assert.Equal(
            ["Põhja Puit OÜ", "Saar OÜ", "Šokolaad OÜ", "Žanr OÜ", "Vaher OÜ", "Õun AS", "Ära OÜ", "Ülle OÜ", "Yoga OÜ"],
            await CustomerNames(kernel, ListReads.Request(3, q: "ou")));
        Assert.Empty(await CustomerNames(kernel, ListReads.Request(10, q: "hja")));
    }

    [Fact]
    public async Task LV98_the_customer_lookup_finds_Pohja_without_the_tilde()
    {
        // [SCENARIO] LV98: the lookup's word keys are folded too, so the search stays a prefix read of the word index.
        var kernel = SearchKernel();

        var (options, read) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, "pohja", LookupDefinition.DefaultLimit);
        var (tilde, _) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, "põhja", LookupDefinition.DefaultLimit);
        var (inside, _) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, "hja", LookupDefinition.DefaultLimit);

        string[] both = [.. new[] { PuitId, PohjaKalaId }.Select(g => g.ToString("D")).Order(StringComparer.Ordinal)];
        Assert.Equal(both, options.Select(o => o.Id).Order(StringComparer.Ordinal));
        Assert.Equal(both, tilde.Select(o => o.Id).Order(StringComparer.Ordinal));
        Assert.Empty(inside);
        Assert.True(read <= 20 * PagedReads.Bound(LookupDefinition.DefaultLimit), $"read {read} states");
    }

    [Fact]
    public async Task LV98_the_invoice_list_finds_the_invoices_of_Pohja_without_the_tilde()
    {
        // [SCENARIO] LV98: the customer name searched on the invoice list (a filtering scan) is folded as well.
        var kernel = SearchKernel();

        Assert.Equal(["SI-1"], await InvoiceNumbers(kernel, ListReads.Request(5, q: "pohja")));
        Assert.Equal(["SI-1"], await InvoiceNumbers(kernel, ListReads.Request(5, q: "puit")));
    }

    // ---- LV99 the slot decides --------------------------------------------------------------------------------------

    /// <summary>A collation that swaps A and Z (and nothing else) in today's key: an order no pack would ship.</summary>
    private sealed class SwapAz : TextCollation
    {
        public static readonly SwapAz Instance = new();

        private SwapAz()
            : base("x-swap-az")
        {
        }

        public override string SortKey(string? text) =>
            new([.. ListKeys.Text(text).Select(c => c switch { 'A' => 'Z', 'Z' => 'A', _ => c })]);
    }

    /// <summary>Answers the company collation slot with <see cref="SwapAz"/> for every company, after the Estonian pack.</summary>
    private sealed class SwapAzModule : IModule
    {
        public string Name => "test.collation";

        public void Register(IModuleBuilder builder) => builder.Provide(TextCollations.Company, new Provider());

        private sealed class Provider : IChainedProvider<CompanyCollationRequest, TextCollation>
        {
            public TextCollation Provide(CompanyCollationRequest request, TextCollation previous, IReadContext reads) => SwapAz.Instance;
        }
    }

    [Fact]
    public async Task LV99_a_later_provider_of_the_collation_slot_decides_the_order()
    {
        // [SCENARIO] LV99: the core decides no order; the slot does. With A and Z swapped, Zoja leads and Aknad is last.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new SwapAzModule()]));
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), .. ExampleCustomers()]);

        var expected = Examples
            .OrderBy(e => SwapAz.Instance.SortKey(EstonianAlphabetModel.Prefix(e.Name)), StringComparer.Ordinal)
            .ThenBy(e => e.Id.ToString("D"), StringComparer.Ordinal)
            .Select(e => e.Name)
            .ToArray();

        var names = await CustomerNames(kernel, ListReads.Request(4, sort: "name"));

        Assert.Equal(expected, names);
        Assert.Equal("Zoja AS", names[0]);
        // Today's key keeps Š, Ž, Õ, Ä, Ö, Ü above Z, so with A and Z swapped Žanr (ŽZN) ends the list, not Aknad (ZKN).
        Assert.Equal("Žanr OÜ", names[^1]);
        Assert.True(Array.IndexOf(names, "Aknad AS") > Array.IndexOf(names, "Yoga OÜ"), "Aknad (ZKN) sorts after Yoga (YOG).");
    }

    // ---- LV100 deterministic, total order (property) ----------------------------------------------------------------

    /// <summary>Names that repeat in mixed case and share three-letter prefixes and keys (ÕUN, SAA, ÄRA, EMI/ÉMI).</summary>
    private static readonly string[] Pool =
    [
        "Õun AS", "õun OÜ", "ÕUNAAED", "Oun", "Saar", "SAAR AS", "Šokk", "Zoja", "Žanr", "Tamm", "Ära", "ära OÜ", "Ööbik",
        "Ülle", "Xenia", "Yoga", "Aknad", "Émile", "Emile", "Vaher", "Wolf",
    ];

    private static readonly Gen<(Guid Id, string Name)[]> Customers =
        Gen.Select(Gen.Int[0, Pool.Length - 1], Gen.Guid).Array[1, 18]
            .Select(picks => picks.DistinctBy(p => p.Item2).Select(p => (p.Item2, Pool[p.Item1])).ToArray());

    /// <summary>The spec's order: the Estonian key of the name's three-character prefix, then the id.</summary>
    private static string[] ExpectedIds(IEnumerable<(Guid Id, string Name)> customers) =>
    [
        .. customers
            .OrderBy(c => EstonianAlphabetModel.Prefix(c.Name), EstonianAlphabetModel.Comparer)
            .ThenBy(c => c.Id.ToString("D"), StringComparer.Ordinal)
            .Select(c => c.Id.ToString("D")),
    ];

    [Fact]
    public void LV100_customers_by_name_are_in_a_total_deterministic_order_ties_by_id_and_the_replay_reads_the_same()
    {
        // [SCENARIO] LV100 (property): every customer once, by the Estonian key of the prefix, then by id (Õun AS, õun OÜ
        // and ÕUNAAED tie on ÕUN; Émile and Emile on EMI); the same read twice, the default order, the replay and -name
        // reversed agree, whatever the page size.
        Gen.Select(Customers, Gen.Int[1, 7]).Sample((customers, limit) =>
        {
            var kernel = NewKernel(null, [.. customers.Select(c => (Command)NewCustomer(c.Id, name: c.Name))]);
            var replay = kernel.Replay();
            string[] Ids(InMemoryKernel k, string? sort) =>
                [.. ListReads.All<CustomerListRow>(k, SalesReadNames.CustomerList, ListReads.Request(limit, sort: sort)).Select(r => r.Id)];

            var expected = ExpectedIds(customers);
            var byName = Ids(kernel, "name");

            Assert.Equal(expected, byName);
            Assert.Equal(byName, Ids(kernel, "name"));
            Assert.Equal(byName, Ids(kernel, null));
            Assert.Equal(byName, Ids(replay, "name"));
            Assert.Equal(byName.Reverse(), Ids(kernel, "-name"));
            Assert.Equal(byName.Reverse(), Ids(replay, "-name"));
        }, iter: 25);
    }

    [Fact]
    public async Task LV100_names_with_one_key_keep_the_id_order_in_both_directions()
    {
        // The tie-breaker made visible: three customers whose prefixes have one key (ÕUN), ids in a known order.
        Guid a = Fixed(31), b = Fixed(32), c = Fixed(33);
        var kernel = NewKernel(null, NewCustomer(b, name: "õun OÜ"), NewCustomer(c, name: "Õun AS"), NewCustomer(a, name: "ÕUNAAED"));

        var ids = (await ListReads.AllAsync<CustomerListRow>(kernel, SalesReadNames.CustomerList, ListReads.Request(1, sort: "name"))).Select(r => r.Id);
        var reversed = (await ListReads.AllAsync<CustomerListRow>(kernel, SalesReadNames.CustomerList, ListReads.Request(1, sort: "-name"))).Select(r => r.Id);

        Assert.Equal(new[] { a, b, c }.Select(g => g.ToString("D")), ids);
        Assert.Equal(new[] { c, b, a }.Select(g => g.ToString("D")), reversed);
    }
}
