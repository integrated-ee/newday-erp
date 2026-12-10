using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>A toy list whose customer filter is a picker over the toy lookup <c>pick-customer</c> (FP3 on a toy module).</summary>
public sealed record PickToyRow(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number")] string Number,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter(Lookup = "pick-customer")] string CustomerId,
    [Label("en", "Code"), Label("et", "Kood"), Filter] string Code);

/// <summary>A toy list whose filter names a lookup nobody registers (FP6).</summary>
public sealed record NoLookupToyRow([Hidden] string Id, [Label("en", "Customer"), Label("et", "Klient"), Filter(Lookup = "nothing")] string CustomerId);

/// <summary>A toy list whose filter is a picker over a lookup that declares filters of its own (FP7).</summary>
public sealed record ScopedLookupToyRow([Hidden] string Id, [Label("en", "Item"), Label("et", "Kirje"), Filter(Lookup = "scoped-item")] string ItemId);

public sealed class ScopedLookupToyModule : IModule
{
    public string Name => "scoped";

    public void Register(IModuleBuilder builder) => builder
        .Query(QueryDefinition.For<ScopedLookupToyRow>("scoped.list", "scoped-row", (_, _, _) => Task.FromResult(new QueryPage([], null))))
        .Lookup(new LookupDefinition("scoped-item", (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([]))
        {
            Filters = ["partyId"],
            FilteredSearch = (_, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([]),
        });
}

public sealed class PickToyModule : IModule
{
    public string Name => "pick";

    public void Register(IModuleBuilder builder) => builder
        .Query(QueryDefinition.For<PickToyRow>("pick.list", "pick-row", (_, _, _) => Task.FromResult(new QueryPage([], null))))
        .Lookup(new LookupDefinition("pick-customer", (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])));
}

public sealed class NoLookupToyModule : IModule
{
    public string Name => "nolookup";

    public void Register(IModuleBuilder builder) =>
        builder.Query(QueryDefinition.For<NoLookupToyRow>("nolookup.list", "nolookup-row", (_, _, _) => Task.FromResult(new QueryPage([], null))));
}

/// <summary>
/// docs/specs/filter-pickers.md (#367) in the generated contracts of the shipped distribution: which filters are pickers
/// and over which lookup (FP3-FP6), the open items' receivables / payables filter (section 3), the shipped views' filter
/// bars (section 4) and, on the real host with the in-memory kernel, the party lookup and the name a picker shows after a
/// reload (FP15, FP16, FP23).
/// </summary>
public sealed class FilterPickersContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static Dictionary<string, JsonObject> UiQueries(ContractSet contracts) =>
        Arr(contracts.ToUiMetadata()["queries"]).Select(Obj).ToDictionary(q => Str(q["name"]), StringComparer.Ordinal);

    private static JsonObject Column(JsonObject query, string name) =>
        Arr(query["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name) ?? throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no column '{name}'.");

    /// <summary>The query's <c>filterLookups</c> as filter → entity; fails when the query has none at all.</summary>
    private static Dictionary<string, string> FilterLookups(JsonObject query) =>
        query["filterLookups"] is JsonObject map
            ? map.ToDictionary(p => p.Key, p => Str(p.Value), StringComparer.Ordinal)
            : throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no 'filterLookups' object.");

    /// <summary>Section 1's table: query → filter → (lookup, en label, et label).</summary>
    public static readonly (string Query, string Filter, string Lookup, string En, string Et)[] Pickers =
    [
        ("open-item.list", "partyId", "party", "Party", "Osapool"),
        ("open-item.list", "currency", "currency", "Currency", "Valuuta"),
        ("sales.invoice-list", "customerId", "customer", "Customer", "Klient"),
        ("sales.credit-memo-list", "customerId", "customer", "Customer", "Klient"),
        ("sales.quote-list", "customerId", "customer", "Customer", "Klient"),
        ("contract.list", "customerId", "customer", "Customer", "Klient"),
        ("purchase.invoice-list", "vendorId", "vendor", "Vendor", "Hankija"),
        ("purchase.credit-memo-list", "vendorId", "vendor", "Vendor", "Hankija"),
        ("crm.opportunity-list", "contactId", "contact", "Contact", "Kontakt"),
        ("project-entry.list", "projectCode", "project", "Project", "Projekt"),
        // operations-web.md (#504), "Filter pickers" (amends §1): one row per query.
        ("stock.document-list", "locationCode", "location", "Location", "Ladu"),
        ("stock.document-list", "itemNo", "item", "Item", "Kaup"),
        ("stock.on-hand", "itemNo", "item", "Item", "Kaup"),
        ("stock.on-hand", "locationCode", "location", "Location", "Ladu"),
        ("stock.position", "itemNo", "item", "Item", "Kaup"),
        ("stock.position", "locationCode", "location", "Location", "Ladu"),
        ("stock.ledger", "itemNo", "item", "Item", "Kaup"),
        ("stock.ledger", "locationCode", "location", "Location", "Ladu"),
        ("standard-cost.list", "activeVersion", "cost-version", "Cost version", "Kuluversioon"),
        ("sales.order-list", "customerId", "customer", "Customer", "Klient"),
        ("sales.order-list", "itemNo", "item", "Item", "Kaup"),
        ("sales.shipment-list", "orderNo", "sales-order", "Sales order", "Müügitellimus"),
        ("sales.shipment-list", "customerId", "customer", "Customer", "Klient"),
        ("sales.return-list", "customerId", "customer", "Customer", "Klient"),
        ("purchase.order-list", "vendorId", "vendor", "Vendor", "Hankija"),
        ("purchase.order-list", "itemNo", "item", "Item", "Kaup"),
        ("purchase.receipt-list", "vendorId", "vendor", "Vendor", "Hankija"),
        ("purchase.receipt-list", "orderNo", "purchase-order", "Purchase order", "Ostutellimus"),
        ("purchase.return-list", "vendorId", "vendor", "Vendor", "Hankija"),
        ("bom.where-used", "componentItemNo", "item", "Component", "Komponent"),
        // production-web.md (#517), "Filter pickers" (amends §1).
        ("production.order-list", "itemNo", "item", "Item", "Kaup"),
        ("production.order-list", "locationCode", "location", "Location", "Ladu"),
        ("production.posting-list", "orderNo", "production-order", "Production order", "Tootmistellimus"),
        ("production.posting-list", "itemNo", "item", "Item", "Kaup"),
        ("production.absorption", "workCenterCode", "work-center", "Work center", "Töökeskus"),
        ("production.absorption", "ruleCode", "overhead-rule", "Overhead rule", "Üldkulu reegel"),
        ("stock.reservations", "itemNo", "item", "Item", "Kaup"),
        ("stock.reservations", "locationCode", "location", "Location", "Ladu"),
        // planning.md (#492): the plan reads (FP70: itemNo also takes several values) and the setup lists of entry 90.
        ("planning.requirements", "itemNo", "item", "Item", "Kaup"),
        ("planning.requirements", "locationCode", "location", "Location", "Ladu"),
        ("planning.proposals", "itemNo", "item", "Item", "Kaup"),
        ("planning.proposals", "locationCode", "location", "Location", "Ladu"),
        ("planning.proposal-set-list", "locationCode", "location", "Location", "Ladu"), // P3: the set list's location filter (PE37)
        ("planning.plan", "itemNo", "item", "Item", "Kaup"),
        ("planning.plan", "locationCode", "location", "Location", "Ladu"),
        ("planning.item-parameter-list", "itemNo", "item", "Item", "Kaup"),
        ("planning.item-parameter-list", "locationCode", "location", "Location", "Ladu"),
        ("planning.sourcing-list", "itemNo", "item", "Item", "Kaup"),
        ("planning.sourcing-list", "vendorId", "vendor", "Vendor", "Hankija"),
        ("planning.cut-pattern-list", "itemNo", "item", "Item", "Kaup"), // planning.md P2 (PE24): the cut pattern list
    ];

    public static TheoryData<string, string, string, string, string> PickerRows
    {
        get
        {
            var data = new TheoryData<string, string, string, string, string>();
            foreach (var p in Pickers)
            {
                data.Add(p.Query, p.Filter, p.Lookup, p.En, p.Et);
            }

            return data;
        }
    }

    // ---- FP3-FP6: the metadata ---------------------------------------------------------------------------------------

    [Fact]
    public void FP3_every_query_says_which_of_its_filters_are_pickers_and_only_the_tables_are()
    {
        // [SCENARIO] FP3: the table of section 1, exactly; every other query an empty object (never absent, so the web app
        // can tell "no pickers" from an older server).
        var queries = UiQueries(Shipped());
        var problems = new List<string>();
        foreach (var (name, query) in queries)
        {
            var expected = Pickers.Where(p => p.Query == name).ToDictionary(p => p.Filter, p => p.Lookup, StringComparer.Ordinal);
            var actual = FilterLookups(query);
            if (!expected.OrderBy(e => e.Key, StringComparer.Ordinal).SequenceEqual(actual.OrderBy(e => e.Key, StringComparer.Ordinal)))
            {
                problems.Add($"{name}: filterLookups {{{string.Join(", ", actual.Select(a => a.Key + ": " + a.Value))}}}, expected {{{string.Join(", ", expected.Select(a => a.Key + ": " + a.Value))}}}");
            }
        }

        Assert.True(queries.Count >= 30, $"only {queries.Count} queries were checked");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [MemberData(nameof(PickerRows))]
    public void FP3_FP4_a_picker_is_a_filter_of_its_query_labelled_with_the_record_in_both_languages(string query, string filter, string lookup, string en, string et)
    {
        // [SCENARIO] FP4: the picker's label is its column's label, so a hidden id column names the record ("Customer"),
        // not its id ("Customer id"); FP3: the filter stays an equality filter of the query.
        var q = UiQueries(Shipped())[query];
        var label = Obj(Column(q, filter)["label"]);

        Assert.Contains(filter, Strings(q["filters"]));
        Assert.Equal(lookup, FilterLookups(q)[filter]);
        Assert.Equal((en, et), (Str(label["en"]), Str(label["et"])));
    }

    [Fact]
    public void FP5_every_lookup_a_picker_names_exists_and_party_is_one_without_filters()
    {
        // [SCENARIO] FP5, derived from the metadata: a picker never asks a lookup that does not exist.
        var metadata = Shipped().ToUiMetadata();
        var lookups = Arr(metadata["lookups"]).Select(Obj).ToDictionary(l => Str(l["entity"]), l => Strings(l["filters"]), StringComparer.Ordinal);
        var named = UiQueries(Shipped()).Values.SelectMany(q => FilterLookups(q).Select(p => (Query: Str(q["name"]), Filter: p.Key, Entity: p.Value))).ToArray();

        Assert.NotEmpty(named);
        Assert.All(named, n => Assert.True(lookups.ContainsKey(n.Entity), $"{n.Query}.{n.Filter} names the lookup '{n.Entity}', which is not in the metadata's lookups."));
        Assert.True(lookups.TryGetValue("party", out var partyFilters), "the payments module registers the party lookup (section 2)");
        Assert.Empty(partyFilters!);
    }

    [Fact]
    public void FP3_a_toy_module_generates_filter_lookups_from_the_attribute_and_an_empty_object_without_one()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new PickToyModule()]));
        var query = UiQueries(contracts)["pick.list"];

        Assert.Equal(new Dictionary<string, string> { ["customerId"] = "pick-customer" }, FilterLookups(query));
        Assert.Equal(["customerId", "code"], Strings(query["filters"]));

        // The column keeps its type: a picker is a filter, not a reference column that would become a link (open question 1).
        Assert.Equal("text", Str(Column(query, "customerId")["type"]));
        Assert.Null(Column(query, "customerId")["reference"]);
    }

    [Fact]
    public void FP6_a_picker_over_a_lookup_nobody_registers_is_a_generation_problem()
    {
        // [SCENARIO] FP6: failing at startup beats a picker whose every search answers 404.
        var error = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([new NoLookupToyModule()])));

        Assert.Contains(
            error.Problems,
            p => p.Contains("nolookup.list", StringComparison.Ordinal) && p.Contains("customerId", StringComparison.Ordinal) && p.Contains("nothing", StringComparison.Ordinal));
    }

    [Fact]
    public void FP7_a_picker_over_a_lookup_that_declares_filters_is_a_generation_problem()
    {
        // [SCENARIO] FP7 (review of #367): the bar's picker asks its lookup with the typed text only, never with filters, so
        // a lookup that needs them (e.g. open-item's partyId) would offer what it was never meant to offer unscoped.
        var error = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([new ScopedLookupToyModule()])));

        Assert.Contains(
            error.Problems,
            p => p.Contains("scoped.list", StringComparison.Ordinal) && p.Contains("itemId", StringComparison.Ordinal) && p.Contains("scoped-item", StringComparison.Ordinal));
    }

    // ---- Section 3: receivables / payables on open items --------------------------------------------------------------

    [Fact]
    public void FP20_open_items_declare_the_party_kind_option_filter_right_after_kind()
    {
        // [SCENARIO] Section 3: an option filter (a select in the bar), its options and labels in both languages; it comes
        // right after kind in the query's filters, so the bar shows it next to Kind (LV50 order).
        var query = UiQueries(Shipped())["open-item.list"];
        var column = Column(query, "partyKind");
        var options = Arr(column["options"]).Select(Obj).ToArray();

        Assert.Equal(["kind", "partyKind", "partyId", "currency", "status"], Strings(query["filters"]));
        Assert.Equal("enum", Str(column["type"]));
        Assert.Equal(("Receivables / payables", "Nõuded / võlad"), (Str(Obj(column["label"])["en"]), Str(Obj(column["label"])["et"])));
        Assert.Equal(["customer", "vendor"], options.Select(o => Str(o["value"])));
        Assert.Equal(["Receivables", "Payables"], options.Select(o => Str(Obj(o["label"])["en"])));
        Assert.Equal(["Nõuded", "Võlad"], options.Select(o => Str(Obj(o["label"])["et"])));
    }

    // ---- Section 4: the shipped views' filter bars ---------------------------------------------------------------------

    private static Dictionary<string, JsonElement> Views() =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static string[] ViewFilters(JsonElement view) =>
        view.TryGetProperty("filters", out var filters) ? [.. filters.EnumerateArray().Select(f => f.GetProperty("field").GetString()!)] : [];

    public static TheoryData<string, string[]> ShippedBars => new()
    {
        { "open-item.list", ["kind", "partyKind", "partyId", "currency", "status", "postingDate", "dueDate"] },
        { "sales.invoice-list", ["customerId", "status", "postingDate"] },
        { "sales.credit-memo-list", ["customerId", "postingDate"] },
        { "purchase.invoice-list", ["vendorId", "status", "postingDate"] },
        { "purchase.credit-memo-list", ["vendorId", "postingDate"] },
        { "sales.quote-list", ["customerId", "status", "quoteDate", "validUntil"] },
        { "contract.list", ["customerId", "interval", "startDate"] },
        { "crm.opportunity-list", ["contactId", "status", "expectedCloseDate"] },
        { "project-entry.list", ["projectCode", "kind", "billable", "status", "date"] },
    };

    [Theory]
    [MemberData(nameof(ShippedBars))]
    public void FP30_the_shipped_views_show_their_pickers_in_the_bars_order(string view, string[] filters)
    {
        // [SCENARIO] Section 4's table, in order: the equality filters (selects and pickers) in the query's order, then the
        // ranges (amended LV50).
        Assert.Equal(filters, ViewFilters(Views()[view]));
    }

    // ---- FP15, FP16, FP20-FP23 over REST (in-memory kernel) -------------------------------------------------------------

    [Fact]
    public async Task FP15_the_party_lookup_offers_customers_and_vendors_and_takes_no_filters()
    {
        await using var books = await PickerBooks.StartAsync();

        var tarn = await books.OkAsync("/lookup/party?q=tarn");
        var all = await books.OkAsync("/lookup/party?limit=100");
        var refused = await books.RefusedAsync("/lookup/party?kind=vendor");

        Assert.Equal([PickerBooks.Tarnija.ToString("D")], tarn.Select(o => Str(Obj(o)["id"])));
        Assert.Equal(["Tarnija AS"], tarn.Select(o => Str(Obj(o)["label"])));
        Assert.Equal(["Aknad ja Uksed AS", "Põhja Puit OÜ", "Tarnija AS"], all.Select(o => Str(Obj(o)["label"])));
        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, "kind"), (refused.Code, refused.Field));
    }

    [Fact]
    public async Task FP11_a_party_option_is_the_customers_or_the_vendors_own_option()
    {
        // [SCENARIO] FP11 on REST: the same id, label and detail, so the number in the detail tells the two apart.
        await using var books = await PickerBooks.StartAsync();

        var party = await books.OkAsync("/lookup/party?limit=100");
        var customers = await books.OkAsync("/lookup/customer?limit=100");
        var vendors = await books.OkAsync("/lookup/vendor?limit=100");

        Assert.Equal(
            customers.Concat(vendors).Select(o => o!.ToJsonString()).Order(StringComparer.Ordinal),
            party.Select(o => o!.ToJsonString()).Order(StringComparer.Ordinal));
    }

    public static TheoryData<string, string> RecordsById => new()
    {
        { "customer", "Aknad ja Uksed AS" },
        { "vendor", "Tarnija AS" },
        { "party", "Tarnija AS" },
        { "party", "Aknad ja Uksed AS" },
        { "currency", "USD" },
        { "project", "WEB-1" },
        { "contact", "Põhja Puit OÜ" },
    };

    [Theory]
    [MemberData(nameof(RecordsById))]
    public async Task FP16_each_pickers_lookup_offers_the_record_whose_id_is_the_text(string entity, string label)
    {
        // [SCENARIO] FP16: how the bar shows the chosen record's name after a reload (FP33): ask the filter's lookup with
        // the id as text, take the option whose id equals it.
        await using var books = await PickerBooks.StartAsync();
        var id = PickerBooks.IdOf(entity, label);

        var options = await books.OkAsync($"/lookup/{entity}?q={Uri.EscapeDataString(id)}");

        var exact = Assert.Single(options.Select(Obj), o => Str(o["id"]) == id);
        Assert.Equal(label, Str(exact["label"]));
    }

    [Fact]
    public async Task FP20_open_items_by_receivables_or_payables_over_rest()
    {
        // [SCENARIO] FP20 on REST: SI-1 (Põhja Puit), SI-2 (Aknad), PI-1 (Tarnija), PR-1 (Aknad), PM-1 (Tarnija).
        await using var books = await PickerBooks.StartAsync();

        var receivables = await books.OkAsync("/queries/open-item.list?partyKind=customer&limit=100");
        var payables = await books.OkAsync("/queries/open-item.list?partyKind=vendor&limit=100");
        var vendorPayments = await books.OkAsync("/queries/open-item.list?partyKind=vendor&kind=payment&limit=100");

        Assert.Equal(["PR-1", "SI-1", "SI-2"], receivables.Select(r => Str(Obj(r)["number"])).Order(StringComparer.Ordinal));
        Assert.All(receivables.Select(Obj), r => Assert.Equal("customer", Str(r["partyKind"])));
        Assert.Equal(["PI-1", "PM-1"], payables.Select(r => Str(Obj(r)["number"])).Order(StringComparer.Ordinal));
        Assert.All(payables.Select(Obj), r => Assert.Equal("vendor", Str(r["partyKind"])));
        Assert.Equal(["PM-1"], vendorPayments.Select(r => Str(Obj(r)["number"])));
    }

    [Theory]
    [InlineData("partyKind=Customer")]
    [InlineData("partyKind=supplier")]
    [InlineData("partyKind=")]
    public async Task FP23_a_party_kind_that_is_not_one_is_an_invalid_filter(string parameter)
    {
        await using var books = await PickerBooks.StartAsync();

        var error = await books.RefusedAsync("/queries/open-item.list?" + parameter);

        Assert.Equal((ContractErrorCodes.QueryInvalidFilter, "partyKind"), (error.Code, error.Field));
    }

    /// <summary>
    /// The real host with the in-memory kernel and the demo company of the Estonian pack: customers Põhja Puit OÜ and
    /// Aknad ja Uksed AS, vendor Tarnija AS, currency USD, project WEB-1, the company contact Põhja Puit OÜ; SI-1 to Põhja
    /// Puit, SI-2 to Aknad, PI-1 of Tarnija, PR-1 received from Aknad, PM-1 paid to Tarnija (none applied).
    /// </summary>
    private sealed class PickerBooks : IAsyncDisposable
    {
        public static readonly Guid Puit = new("00000000-0000-4000-8000-0000003670a1");
        public static readonly Guid Aknad = new("00000000-0000-4000-8000-0000003670a2");
        public static readonly Guid Tarnija = new("00000000-0000-4000-8000-0000003670b1");
        public static readonly Guid PohjaContact = new("00000000-0000-4000-8000-0000003670d1");

        private readonly WebApplication _app;

        private PickerBooks(WebApplication app)
        {
            _app = app;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public static string IdOf(string entity, string label) => (entity, label) switch
        {
            (_, "Aknad ja Uksed AS") => Aknad.ToString("D"),
            (_, "Tarnija AS") => Tarnija.ToString("D"),
            ("contact", "Põhja Puit OÜ") => PohjaContact.ToString("D"),
            ("currency", "USD") => "USD",
            ("project", "WEB-1") => "WEB-1",
            _ => throw new ArgumentOutOfRangeException(nameof(label), label, "not a record of the books"),
        };

        private static DateOnly Nov(int day) => new(2026, 11, day);

        public static async Task<PickerBooks> StartAsync()
        {
            var modules = global::NewDay.Server.Distribution.Modules().ToArray();
            var kernel = new InMemoryKernel(modules);
            var context = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
            Given(kernel, context, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
            var person = context with { Actor = new Actor("seed-person", ActorKind.Person), Provenance = new Provenance(TestContexts.Reason) };
            foreach (var command in Seed())
            {
                Given(kernel, person, CommandPlan.Of(command));
            }

            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            return new PickerBooks(app);
        }

        private static SalesLine Sale(decimal quantity, decimal price) => new("Consulting", quantity, price, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

        private static IEnumerable<Command> Seed()
        {
            static Guid Id() => Guid.NewGuid();
            var domestic = PartyVatTreatment.Domestic;

            yield return new CreateCustomer(Id(), Puit, "Põhja Puit OÜ", EstonianPostingGroups.Domestic, 14, "10003671", "EE100003671", "Tartu mnt 1, Tallinn", VatTreatment: domestic);
            yield return new CreateCustomer(Id(), Aknad, "Aknad ja Uksed AS", EstonianPostingGroups.Domestic, 30, "10003672", "EE100003672", "Pärnu mnt 2, Tallinn", VatTreatment: domestic);
            yield return new CreateVendor(Id(), Tarnija, "Tarnija AS", EstonianPostingGroups.Domestic, 14, VatTreatment: domestic);
            yield return new CreateCurrency(Id(), "USD", "US dollar", 2);
            ProjectTask[] tasks = [new("DEV", "Development")];
            yield return new CreateProject(Id(), "WEB-1", "Acme web shop", Puit, BillingMethod.TimeAndMaterials, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, tasks);
            yield return new CreateContact(Id(), PohjaContact, ContactKind.Company, "Põhja Puit OÜ", Email: "info@pohjapuit.ee");

            yield return new PostSalesInvoice(Id(), Puit, Nov(1), [Sale(1m, 100m)]);
            yield return new PostSalesInvoice(Id(), Aknad, Nov(3), [Sale(3m, 100m)]);
            yield return new PostPurchaseInvoice(Id(), Tarnija, "A-100", Nov(4), Nov(4), [new PurchaseLine("Paper", 1m, 62m, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)]);
            yield return new RecordReceivedPayment(Id(), Aknad, Nov(12), EstonianAccounts.Bank, 50m);
            yield return new RecordMadePayment(Id(), Tarnija, Nov(13), EstonianAccounts.Bank, 20m, null, null, null);
        }

        private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
        {
            var result = kernel.Execute(context, plan);
            Assert.True(result.Committed && result.Succeeded, $"Test setup {ContractNameAttribute.Of(plan.Commands[0].GetType())} must commit; got " + KernelJson.Canonical(result.Errors));
        }

        public async Task<JsonArray> OkAsync(string path)
        {
            using var response = await Client.GetAsync(path, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
            return Arr(JsonNode.Parse(text));
        }

        public async Task<TypedError> RefusedAsync(string path)
        {
            using var response = await Client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return await SingleErrorAsync(response);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }
}
