using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/filter-pickers.md section 3 (#367): open items by receivables or payables (<c>partyKind</c>). The examples
/// are list-usability-2 section 2.1's (C "Acme OÜ", D "Acme AS", V "Tarnija AS"; SI-1, SI-2, PI-1, SI-3 in USD, PR-1
/// unapplied, SI-4 and PR-2 closed) and PM-1, 20.00 paid to V on 13 Nov, applied to nothing. Due dates: PR-1 12 Nov,
/// PM-1 13 Nov, SI-1 15 Nov, SI-2 17 Nov, PI-1 18 Nov, SI-3 24 Nov; closed PR-2 25 Nov, SI-4 4 Dec.
/// </summary>
public sealed class FilterPickersOpenItemTests
{
    private static readonly DateOnly Nov4 = new(2026, 11, 4);
    private static readonly DateOnly Nov25 = new(2026, 11, 25);

    private const string Customer = "customer";
    private const string Vendor = "vendor";

    private static InMemoryKernel Examples() => NewKernel(
        NewCustomer(),
        NewCustomer(CustomerD, "Acme AS"),
        NewVendor(),
        CreateUsd(),
        UsdRate(Nov1, 0.92m),
        Invoice124(CustomerC, postingDate: Nov1),
        new PostSalesInvoice(Id(), CustomerD, Nov3, [Line(3m, 100.00m), Line(1m, 50.00m)]),
        PurchaseInvoice("PI-1", 62.00m, postingDate: Nov4),
        Invoice124(CustomerC, Usd, Nov10),
        Receive(50.00m, postingDate: Nov12, customerId: CustomerD),
        new PostSalesInvoice(Id(), CustomerD, Nov20, [Line(1m, 100.00m)]),
        Receive(124.00m, postingDate: Nov25, customerId: CustomerD, applications: [Apply("SI-4")]),
        Pay(20.00m, postingDate: Nov13));

    private static string[] Read(InMemoryKernel kernel, params (string, string?)[] filters) =>
        OpenItemListReads.Numbers(OpenItemListReads.All(kernel, OpenItemListReads.Request(2, filters: OpenItemListReads.Filters(filters))));

    [Fact]
    public void FP20_receivables_are_the_customers_items_and_payables_the_vendors()
    {
        // [SCENARIO] FP20: due date, then number, as every open item read (L31).
        var kernel = Examples();
        Assert.Equal(["PR-1", "PM-1", "SI-1", "SI-2", "PI-1", "SI-3"], Read(kernel));

        Assert.Equal(["PR-1", "SI-1", "SI-2", "SI-3"], Read(kernel, ("partyKind", Customer)));
        Assert.Equal(["PM-1", "PI-1"], Read(kernel, ("partyKind", Vendor)));
    }

    [Fact]
    public void FP21_party_kind_tells_apart_the_payments_that_kind_alone_cannot()
    {
        // [SCENARIO] FP21: kind=payment holds both a payment received and a payment made.
        var kernel = Examples();
        Assert.Equal(["PR-1", "PM-1"], Read(kernel, ("kind", OpenItemKinds.Payment)));

        Assert.Equal(["PR-1"], Read(kernel, ("partyKind", Customer), ("kind", OpenItemKinds.Payment)));
        Assert.Equal(["PM-1"], Read(kernel, ("partyKind", Vendor), ("kind", OpenItemKinds.Payment)));
        Assert.Empty(Read(kernel, ("partyKind", Vendor), ("kind", OpenItemKinds.SalesInvoice)));
    }

    [Fact]
    public void FP22_party_kind_combines_with_status_currency_and_party()
    {
        // [SCENARIO] FP22.
        var kernel = Examples();

        Assert.Equal(["PR-2", "SI-4"], Read(kernel, ("partyKind", Customer), ("status", OpenItemStatus.Closed)));
        Assert.Empty(Read(kernel, ("partyKind", Vendor), ("status", OpenItemStatus.Closed)));
        Assert.Equal(["SI-3"], Read(kernel, ("partyKind", Customer), ("currency", Usd)));
        Assert.Equal(["SI-1", "SI-3"], Read(kernel, ("partyKind", Customer), ("partyId", CustomerC.ToString("D"))));
        Assert.Empty(Read(kernel, ("partyKind", Vendor), ("partyId", CustomerC.ToString("D"))));
    }

    [Fact]
    public void FP22_party_kind_with_search_sort_and_a_due_date_range()
    {
        // "as" finds both sides: Acme AS (PR-1, SI-2) and Tarnija AS (PM-1, PI-1); the party kind keeps the vendor's.
        var kernel = Examples();
        var both = OpenItemListReads.Request(1, q: "as", sort: "-number", dueDate: (null, new DateOnly(2026, 11, 20)));
        var vendors = both with { Filters = OpenItemListReads.Filters(("partyKind", Vendor)) };
        var customers = both with { Filters = OpenItemListReads.Filters(("partyKind", Customer)) };

        Assert.Equal(["SI-2", "PR-1", "PM-1", "PI-1"], OpenItemListReads.Numbers(OpenItemListReads.All(kernel, both)));
        Assert.Equal(["PM-1", "PI-1"], OpenItemListReads.Numbers(OpenItemListReads.All(kernel, vendors)));
        Assert.Equal(["SI-2", "PR-1"], OpenItemListReads.Numbers(OpenItemListReads.All(kernel, customers)));
    }

    [Theory]
    [InlineData("Customer")]
    [InlineData("Customers")]
    [InlineData("Partykind")]
    [InlineData("Receivables")]
    public void FP26_a_private_customer_named_like_the_party_kind_partition_is_invoiced_and_listed(string name)
    {
        // [SCENARIO] FP26: the partition `|partyKind:customer` is a declared filter with a declared option, so the kernel's
        // personal-data check masks both; a partition that spelled the kind under another label, or put the name in it,
        // would be refused (personal-data.in-list-index) and this setup would not commit.
        var customer = Guid.NewGuid();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(
            kernel,
            TestContexts.Default,
            NewCompany(),
            ApplyPack(),
            new CreateCustomer(Id(), customer, name, EstonianPostingGroups.Domestic, 14, null, null, name + " 1, Tartu", PartyVatTreatment.Domestic),
            new PostSalesInvoice(Id(), customer, Nov5, [Line(1m, 100.00m)]),
            Receive(30.00m, customerId: customer));

        var rows = OpenItemListReads.All(kernel, OpenItemListReads.Request(10, filters: OpenItemListReads.Filters(("partyKind", Customer))));

        Assert.Equal(["PR-1", "SI-1"], OpenItemListReads.Numbers(rows));
        Assert.All(rows, r => Assert.Equal(name, r.PartyName));
        Assert.Empty(OpenItemListReads.All(kernel, OpenItemListReads.Request(10, filters: OpenItemListReads.Filters(("partyKind", Vendor)))));
    }
}

/// <summary>
/// docs/specs/filter-pickers.md FP52 (#367): every partition an open item is listed under is the company's GUID followed by
/// fixed labels and codes or GUIDs: no name of a party (here a private customer and a vendor) in any part.
/// </summary>
public sealed class FilterPickersOpenItemPartitionTests
{
    private static readonly HashSet<string> Codes = new(
        [
            OpenItemStatus.Open, OpenItemStatus.Closed, OpenItemStatus.Reversed,
            OpenItemKinds.SalesInvoice, OpenItemKinds.SalesCreditMemo, OpenItemKinds.Payment, OpenItemKinds.PurchaseInvoice, OpenItemKinds.PurchaseCreditMemo,
            "customer", "vendor",
        ],
        StringComparer.Ordinal);

    private static bool IsGuid(string text) => Guid.TryParse(text, out _);

    [Fact]
    public void FP52_open_item_partitions_hold_only_the_company_codes_and_guids()
    {
        var mari = Guid.NewGuid();
        var kernel = NewKernel(
            new CreateCustomer(Id(), mari, "Mari Maasikas", EstonianPostingGroups.Domestic, 14, null, null, "Tamme 1, Tartu", PartyVatTreatment.Domestic),
            NewVendor(),
            new PostSalesInvoice(Id(), mari, Nov5, [Line(1m, 100.00m)]),
            Receive(30.00m, customerId: mari),
            new PostSalesInvoice(Id(), mari, Nov5, [Line(1m, 100.00m)]),
            Receive(124.00m, postingDate: Nov12, customerId: mari, applications: [Apply("SI-2")]),
            PurchaseInvoice("PI-1", 62.00m),
            Pay(20.00m, postingDate: Nov13));

        var problems = new List<string>();
        var partitions = 0;
        foreach (var no in new[] { "SI-1", "SI-2", "PR-1", "PR-2", "PI-1", "PM-1" })
        {
            foreach (var placement in kernel.Catalog.ListIndexEntries(PaymentStreams.OpenItem(Company, no), Item(kernel, no)))
            {
                partitions++;
                var parts = placement.Partition.Split('|');
                if (!IsGuid(parts[0]))
                {
                    problems.Add($"{no} {placement.Index}: '{placement.Partition}' does not start with the company id");
                }

                foreach (var part in parts.Skip(1))
                {
                    var colon = part.IndexOf(':', StringComparison.Ordinal);
                    var label = colon < 0 ? part : part[..colon];
                    var value = colon < 0 ? null : part[(colon + 1)..];
                    var ok = label.Length > 0 && label.All(char.IsAsciiLetter) && (value is null
                        ? label == "words"
                        : IsGuid(value) || Codes.Contains(value) || (label == "sort" && value.Length > 0 && value.All(char.IsAsciiLetter)));
                    if (!ok || part.Contains("maas", StringComparison.OrdinalIgnoreCase) || part.Contains("tarn", StringComparison.OrdinalIgnoreCase))
                    {
                        problems.Add($"{no} {placement.Index}: part '{part}' of '{placement.Partition}' is neither a label with a code or GUID nor a sort or word partition");
                    }
                }
            }
        }

        Assert.True(partitions >= 6, $"only {partitions} partitions were checked");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}

/// <summary>docs/specs/filter-pickers.md FP24 (#367): <c>partyKind</c> is a partition, so it alone reads O(page) among 1 503 open items.</summary>
public sealed class FilterPickersOpenItemScaleTests(FifteenHundredOpenItems data) : IClassFixture<FifteenHundredOpenItems>
{
    private const int Limit = 20;

    [Fact]
    public async Task FP24_the_payables_among_1500_receivables_read_only_their_page()
    {
        var (rows, next, read) = await OpenItemListReads.PageAsync(data.Kernel, OpenItemListReads.Request(Limit, filters: OpenItemListReads.Filters(("partyKind", "vendor"))));

        Assert.Equal(["PI-1", "PI-2", "PI-3"], OpenItemListReads.Numbers(rows));
        Assert.Null(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"partyKind=vendor read {read} states");
    }

    [Fact]
    public async Task FP24_the_first_page_of_receivables_is_the_first_sales_invoices_by_due_date_and_reads_only_its_page()
    {
        var expected = data.All.Where(r => r.Number.StartsWith("SI-", StringComparison.Ordinal)).Take(Limit).Select(r => r.Number);

        var (rows, next, read) = await OpenItemListReads.PageAsync(data.Kernel, OpenItemListReads.Request(Limit, filters: OpenItemListReads.Filters(("partyKind", "customer"))));

        Assert.Equal(expected, OpenItemListReads.Numbers(rows));
        Assert.NotNull(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"partyKind=customer read {read} states");
    }
}

/// <summary>
/// docs/specs/filter-pickers.md FP25 (#367) over the payments property generator (customers C and D, vendor V): any
/// combination of <c>partyKind</c> with search, sort, kind, party, currency, status and both date ranges, any limit, gives
/// exactly the rows of the list with the same status whose party is of that kind and that satisfy every other condition,
/// in the requested order, each once; the replayed kernel reads the same.
/// </summary>
public sealed class FilterPickersOpenItemPropertyTests
{
    private static readonly string?[] Searches = [null, "si-1", "pr", "pm", "pi-", "acme", "beta", "zz"];
    private static readonly string?[] Sorts = [null, "number", "-number", "partyName", "-partyName", "postingDate", "-dueDate"];
    private static readonly string?[] Kinds = [null, OpenItemKinds.SalesInvoice, OpenItemKinds.Payment, OpenItemKinds.PurchaseInvoice];
    private static readonly string[] PartyKinds = ["customer", "vendor"];
    private static readonly string?[] Statuses = [null, OpenItemStatus.Closed, OpenItemStatus.Reversed];
    private static readonly string?[] Parties = [null, CustomerC.ToString("D"), VendorV.ToString("D")];
    private static readonly string?[] Currencies = [null, Eur, Usd];

    private static readonly HashSet<string> CustomerIds = new([CustomerC.ToString("D"), CustomerD.ToString("D")], StringComparer.Ordinal);

    [Fact]
    public void FP25_any_combination_with_party_kind_gives_exactly_the_matching_rows_and_the_replay_reads_the_same() =>
        KernelProperties.Check(PaymentsPropertyTests.NewPaymentsKernel, PaymentsPropertyTests.Commands, Invariants, iterations: 40, maxLength: 15);

    private static string KindOf(OpenItemListRow row) => CustomerIds.Contains(row.PartyId) ? "customer" : "vendor";

    private static void Invariants(InMemoryKernel kernel)
    {
        var seed = kernel.Streams().Count;
        var replay = kernel.Replay();
        for (var i = 0; i < 12; i++)
        {
            var n = seed + (i * 7919);
            var partyKind = PartyKinds[n % PartyKinds.Length];
            var q = Searches[(n / 2) % Searches.Length];
            var sort = Sorts[(n / 3) % Sorts.Length];
            var kind = Kinds[(n / 5) % Kinds.Length];
            var status = Statuses[(n / 7) % Statuses.Length];
            var party = Parties[(n / 11) % Parties.Length];
            var currency = Currencies[(n / 13) % Currencies.Length];
            var day = 1 + (n % 20);
            (DateOnly?, DateOnly?)? posting = (n / 17) % 3 == 0 ? (new DateOnly(2026, 11, day), null) : null;
            (DateOnly?, DateOnly?)? due = (n / 19) % 3 == 0 ? (null, new DateOnly(2026, 11, Math.Min(30, day + 10))) : null;
            var limit = 1 + (n % 4);

            var all = OpenItemListReads.All(kernel, OpenItemListReads.Request(QueryDefinition.MaxLimit, filters: OpenItemListReads.Filters(("status", status))));
            var kept = all.Where(r =>
                KindOf(r) == partyKind
                && OpenItemListReads.Matches(q, r)
                && (kind is null || r.Kind == kind)
                && (party is null || r.PartyId == party)
                && (currency is null || r.Currency == currency)
                && (posting is not { } p || r.PostingDate >= p.Item1)
                && (due is not { } d || r.DueDate <= d.Item2)).ToList();
            var expected = sort is null ? OpenItemListReads.Numbers(kept) : OpenItemListReads.Sorted(kept, sort);

            var request = OpenItemListReads.Request(
                limit,
                q,
                sort,
                OpenItemListReads.Filters(("status", status), ("partyKind", partyKind), ("kind", kind), ("partyId", party), ("currency", currency)),
                posting,
                due);
            var got = OpenItemListReads.Numbers(OpenItemListReads.All(kernel, request));

            Assert.True(
                expected.SequenceEqual(got, StringComparer.Ordinal),
                $"partyKind={partyKind} q={q} sort={sort} kind={kind} status={status} party={party} currency={currency} posting={posting} due={due} limit={limit}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", got)}]");
            Assert.Equal(got, OpenItemListReads.Numbers(OpenItemListReads.All(replay, request)));
        }
    }
}

/// <summary>
/// docs/specs/filter-pickers.md section 2 (#367): the <c>party</c> lookup offers exactly the customer and vendor lookups'
/// options for a text, in label then id order, at most <c>limit</c>, reading O(limit); it takes no filters.
/// </summary>
public sealed class PartyLookupTests
{
    private static LookupDefinition Lookup(InMemoryKernel kernel, string entity) =>
        Assert.Single(kernel.Catalog.Lookups, l => l.Entity == entity);

    private static async Task<(LookupOption[] Options, int StatesRead)> SearchAsync(InMemoryKernel kernel, string entity, string text, int limit = 100)
    {
        var store = new CountingStateStore(kernel);
        var options = await Lookup(kernel, entity).SearchAsync(OpenItemReads.Scope(kernel, store), new LookupRequest(text, limit, new Dictionary<string, string>()), Ct);
        return ([.. options], store.StatesRead);
    }

    private static async Task<string[]> LabelsAsync(InMemoryKernel kernel, string text, int limit = 100) =>
        [.. (await SearchAsync(kernel, "party", text, limit)).Options.Select(o => o.Label)];

    /// <summary>The order of section 2: label upper-cased invariant, ordinal, then id.</summary>
    private static LookupOption[] InPartyOrder(IEnumerable<LookupOption> options) =>
        [.. options.OrderBy(o => o.Label.ToUpperInvariant(), StringComparer.Ordinal).ThenBy(o => o.Id, StringComparer.Ordinal)];

    [Fact]
    public async Task FP10_customers_and_vendors_by_name_matched_by_word_start_or_id()
    {
        // [SCENARIO] FP10: C "Acme OÜ", D "Beta AS", V "Tarnija AS". The test ids share their first 32 characters, so the
        // id prefix that finds only V is V's id without its last two characters.
        var kernel = NewKernel(NewCustomer(), NewCustomer(CustomerD, CustomerDName), NewVendor());
        var v = VendorV.ToString("D");

        Assert.Equal(["Acme OÜ", "Beta AS", "Tarnija AS"], await LabelsAsync(kernel, ""));
        Assert.Equal(["Tarnija AS"], await LabelsAsync(kernel, "tarn"));
        Assert.Equal(["Beta AS"], await LabelsAsync(kernel, "BETA"));
        Assert.Equal(["Tarnija AS"], await LabelsAsync(kernel, v[..^2]));
        Assert.Equal([v], (await SearchAsync(kernel, "party", v)).Options.Select(o => o.Id));
        Assert.Empty(await LabelsAsync(kernel, "arnija"));
    }

    [Fact]
    public async Task FP11_each_option_is_the_customers_or_the_vendors_own_option()
    {
        // [SCENARIO] FP11: same id, label and detail as the customer and vendor lookups give.
        var kernel = NewKernel(NewCustomer(), NewCustomer(CustomerD, CustomerDName), NewVendor());

        var party = (await SearchAsync(kernel, "party", "")).Options;
        var customers = (await SearchAsync(kernel, "customer", "")).Options;
        var vendors = (await SearchAsync(kernel, "vendor", "")).Options;

        Assert.Equal(InPartyOrder(customers.Concat(vendors)), party);
        Assert.Equal(3, party.Length);
    }

    [Fact]
    public async Task FP12_a_company_that_is_both_customer_and_vendor_is_offered_twice()
    {
        var customer = Guid.NewGuid();
        var vendor = Guid.NewGuid();
        var kernel = NewKernel(NewCustomer(customer, "Puit OÜ"), NewVendor(vendor, "Puit OÜ"));

        var options = (await SearchAsync(kernel, "party", "puit")).Options;

        Assert.Equal(
            new[] { customer.ToString("D"), vendor.ToString("D") }.Order(StringComparer.Ordinal),
            options.Select(o => o.Id).Order(StringComparer.Ordinal));
        Assert.All(options, o => Assert.Equal("Puit OÜ", o.Label));
    }

    [Fact]
    public async Task FP12_the_party_lookup_takes_no_filters()
    {
        var kernel = NewKernel(NewCustomer(), NewVendor());

        Assert.Empty(Lookup(kernel, "party").Filters);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Lookup(kernel, "party").SearchAsync(OpenItemReads.Scope(kernel, kernel), new LookupRequest("", 20, new Dictionary<string, string> { ["kind"] = "vendor" }), Ct));
    }

    [Fact]
    public async Task FP13_among_300_customers_a_search_and_a_first_page_read_only_their_options()
    {
        // [SCENARIO] FP13: reads O(limit) (the customer and vendor lookups' indexes, never every party).
        var commands = new List<Command> { NewVendor() };
        for (var i = 0; i < 300; i++)
        {
            commands.Add(NewCustomer(Guid.NewGuid(), $"Kunde {i:000} OÜ"));
        }

        var kernel = NewKernel([.. commands]);

        var (tarn, tarnRead) = await SearchAsync(kernel, "party", "tarn", 20);
        var (first, firstRead) = await SearchAsync(kernel, "party", "", 20);

        Assert.Equal(["Tarnija AS"], tarn.Select(o => o.Label));

        // Not necessarily Kunde 000-019: the customer lookup's index keeps only a name's first three characters
        // (personal-data decision 3), so all 300 tie on KUN and a page of 20 is any 20 of them (paged-read-models L24,
        // ADR 0015 item 10). The page is 20 different customers, each a match, shown in label then id order; Tarnija AS
        // sorts after every Kunde and is not among them.
        var kunde = new System.Text.RegularExpressions.Regex(@"^Kunde \d{3} OÜ$");
        Assert.Equal(20, first.Length);
        Assert.Equal(20, first.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(first, o => Assert.Matches(kunde, o.Label));
        Assert.Equal(InPartyOrder(first), first);
        Assert.True(tarnRead <= PartyBound(20), $"q=tarn read {tarnRead} states");
        Assert.True(firstRead <= PartyBound(20), $"q= read {firstRead} states");
    }

    /// <summary>
    /// The party lookup's read bound (FP13, review of #367): it runs the customer and the vendor lookup, so its bound is the
    /// sum of theirs, 2 × (4 × (n + 1) + 20), whatever the number of parties.
    /// </summary>
    private static int PartyBound(int limit) => 2 * OpenItemReads.Bound(limit);

    [Fact]
    public async Task FP13_with_many_matching_customers_and_vendors_a_page_reads_at_most_both_lookups_bounds()
    {
        // [SCENARIO] FP13: 150 customers "Alfa nnn OÜ" and 150 vendors "Aru nnn AS" all match "a", so both lookups read a
        // full page. Every Alfa sorts before every Aru and the customers offer 20 of them, so the merged page is 20 Alfas
        // (any 20: names tie on their first three characters), in label then id order.
        var commands = new List<Command>();
        for (var i = 0; i < 150; i++)
        {
            commands.Add(NewCustomer(Guid.NewGuid(), $"Alfa {i:000} OÜ"));
            commands.Add(NewVendor(Guid.NewGuid(), $"Aru {i:000} AS"));
        }

        var kernel = NewKernel([.. commands]);

        var (page, read) = await SearchAsync(kernel, "party", "a", 20);
        var (vendorsOnly, vendorsRead) = await SearchAsync(kernel, "party", "aru", 20);

        Assert.Equal(20, page.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(page, o => Assert.Matches(@"^Alfa \d{3} OÜ$", o.Label));
        Assert.Equal(InPartyOrder(page), page);
        Assert.True(read <= PartyBound(20), $"q=a read {read} states, more than both lookups' bounds ({PartyBound(20)})");

        Assert.Equal(20, vendorsOnly.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(vendorsOnly, o => Assert.Matches(@"^Aru \d{3} AS$", o.Label));
        Assert.True(vendorsRead <= PartyBound(20), $"q=aru read {vendorsRead} states");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task FP14_the_party_lookup_is_the_union_of_the_customer_and_vendor_lookups(int seed)
    {
        // [SCENARIO] FP14 (property over seeds): names repeat across customers and vendors and in mixed case.
        string[] names = ["Puit OÜ", "puit AS", "Aknad AS", "Tarnija AS", "Saare Kala OÜ", "Mari Maasikas", "acme OÜ"];
        var random = new Random(seed);
        var commands = new List<Command>();
        for (var i = 0; i < 12; i++)
        {
            var name = names[random.Next(names.Length)];
            commands.Add(random.Next(2) == 0 ? NewCustomer(Guid.NewGuid(), name) : NewVendor(Guid.NewGuid(), name));
        }

        var kernel = NewKernel([.. commands]);
        foreach (var q in new[] { "", "puit", "PUIT", "a", "as", "oü", "maasikas", "zz", "0" })
        {
            var customers = (await SearchAsync(kernel, "customer", q)).Options;
            var vendors = (await SearchAsync(kernel, "vendor", q)).Options;
            var party = (await SearchAsync(kernel, "party", q)).Options;

            Assert.True(
                InPartyOrder(customers.Concat(vendors)).SequenceEqual(party),
                $"seed {seed}, q='{q}': expected [{string.Join(", ", InPartyOrder(customers.Concat(vendors)).Select(o => o.Label + "/" + o.Id))}], got [{string.Join(", ", party.Select(o => o.Label + "/" + o.Id))}]");
        }
    }
}
