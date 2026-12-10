using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>Reads of a list with search, sort, filters and ranges (docs/specs/list-usability-2.md), for the CRM lists.</summary>
internal static class CrmListReads
{
    public static QueryRequest Request(int limit, string? q = null, string? sort = null, IReadOnlyDictionary<string, string>? filters = null, IReadOnlyDictionary<string, QueryRange>? ranges = null) =>
        new(filters ?? new Dictionary<string, string>(), null, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
            Ranges = ranges ?? new Dictionary<string, QueryRange>(),
        };

    public static Dictionary<string, string> Filters(params (string Name, string? Value)[] filters) =>
        filters.Where(f => f.Value is not null).ToDictionary(f => f.Name, f => f.Value!, StringComparer.Ordinal);

    public static Dictionary<string, QueryRange> Ranges(params (string Name, DateOnly? From, DateOnly? To)[] ranges) =>
        ranges.Where(r => r.From is not null || r.To is not null).ToDictionary(r => r.Name, r => new QueryRange(r.From, r.To), StringComparer.Ordinal);

    /// <summary>Every page through the cursors; a filtering scan may end a page early with a cursor (LU14).</summary>
    public static List<TRow> All<TRow>(InMemoryKernel kernel, string query, QueryRequest request)
    {
        var definition = Assert.Single(kernel.Catalog.Queries, x => x.Name == query);
        var rows = new List<TRow>();
        for (var guard = 0; guard < 10_000; guard++)
        {
            var page = definition.Read(PagedReadProbe.Scope(kernel, kernel), request, Ct).GetAwaiter().GetResult();
            Assert.True(page.Rows.Count <= request.Limit);
            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    public static async Task<(TRow[] Rows, string? Next, int StatesRead)> FirstPageAsync<TRow>(InMemoryKernel kernel, string query, QueryRequest request)
    {
        var store = new CountingStateStore(kernel);
        var page = await Assert.Single(kernel.Catalog.Queries, x => x.Name == query).Read(PagedReadProbe.Scope(kernel, store), request, Ct);
        return ([.. page.Rows.Cast<TRow>()], page.Next, store.StatesRead);
    }

    public static bool Matches(string? q, params string?[] fields) =>
        q is null || ListKeys.SearchText(q).Length == 0 || fields.Any(f => f is not null && ListKeys.Matches(new LookupOption(f, f), q));

    public static int Names(string? a, string? b) => string.CompareOrdinal(a?.ToUpperInvariant(), b?.ToUpperInvariant());

    /// <summary>
    /// A personal name in a sort key (personal-data decision 3, ADR 0026 item 5): its first three characters, upper-cased
    /// invariant, compared ordinal. Lists sorted by a customer's name sort by this prefix, then by number.
    /// </summary>
    public static int NamePrefixes(string? a, string? b) => string.CompareOrdinal(Prefix(a), Prefix(b));

    private static string Prefix(string? name) => (name is null ? "" : name.Length <= 3 ? name : name[..3]).ToUpperInvariant();

    /// <summary>
    /// The quote number order (spec section 1 "Orders"): a quote without a number first; then the series text, the number
    /// as a number and the revision ascending. "SQ-2/2" is SQ-2's revision 2 (crm R36), so it sorts as (SQ-, 2, 2), between
    /// SQ-1 and SQ-3, never by its shown text.
    /// </summary>
    public static int Numbers(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return (a is null ? 0 : 1) - (b is null ? 0 : 1);
        }

        static (string Series, long No, long Revision) Split(string shown)
        {
            var slash = shown.LastIndexOf('/');
            var revision = slash > 0 ? long.Parse(shown[(slash + 1)..], CultureInfo.InvariantCulture) : 1;
            var no = slash > 0 ? shown[..slash] : shown;
            var i = no.Length;
            while (i > 0 && char.IsAsciiDigit(no[i - 1]))
            {
                i--;
            }

            return (no[..i], i < no.Length ? long.Parse(no[i..], CultureInfo.InvariantCulture) : 0, revision);
        }

        var x = Split(a);
        var y = Split(b);
        var c = string.CompareOrdinal(x.Series, y.Series);
        return c != 0 ? c : x.No != y.No ? x.No.CompareTo(y.No) : x.Revision.CompareTo(y.Revision);
    }

    /// <summary>By the column, then by the key, ascending; descending is the exact reverse.</summary>
    public static List<TRow> Sorted<TRow>(IEnumerable<TRow> rows, Comparison<TRow> byColumn, Comparison<TRow> byKey, bool descending)
    {
        var list = rows.ToList();
        list.Sort((a, b) => byColumn(a, b) is var c && c != 0 ? c : byKey(a, b));
        if (descending)
        {
            list.Reverse();
        }

        return list;
    }
}

/// <summary>
/// docs/specs/list-usability-2.md section 2.4 (#364): contacts, opportunities and quotes searched, sorted and filtered.
/// </summary>
public sealed class ListUsabilityCrmTests
{
    private static readonly Guid AknadContact = new("00000000-0000-4000-8000-0000003640a2");

    private static string[] ContactNames(InMemoryKernel kernel, QueryRequest request) =>
        [.. CrmListReads.All<ContactListRow>(kernel, CrmReadNames.ContactList, request).Select(r => r.Name)];

    [Fact]
    public void LV32_contacts_search_name_company_and_email_and_filter_by_kind()
    {
        // [SCENARIO] LV32: Põhja Puit OÜ (info@pohjapuit.ee), Aknad AS, Mari Maasikas (mari@pohjapuit.ee) at Põhja Puit.
        var kernel = NewKernel(
            NewCompanyContact(),
            new CreateContact(Id(), AknadContact, ContactKind.Company, "Aknad AS", Email: "info@aknad.ee"),
            NewPerson());

        Assert.Equal(["Mari Maasikas"], ContactNames(kernel, CrmListReads.Request(2, q: "mari")));
        Assert.Equal(["Mari Maasikas", "Põhja Puit OÜ"], ContactNames(kernel, CrmListReads.Request(2, q: "pohjapuit")));
        Assert.Equal(["Mari Maasikas", "Põhja Puit OÜ"], ContactNames(kernel, CrmListReads.Request(2, q: "põhja")));
        Assert.Equal(["Aknad AS", "Põhja Puit OÜ"], ContactNames(kernel, CrmListReads.Request(2, q: "info")));
        Assert.Equal(["Mari Maasikas"], ContactNames(kernel, CrmListReads.Request(2, filters: CrmListReads.Filters(("kind", "person")))));
        Assert.Empty(ContactNames(kernel, CrmListReads.Request(2, q: "aasikas")));
    }

    private static InMemoryKernel Opportunities()
    {
        var erp = Guid.NewGuid();
        var kernel = NewKernel(NewCompanyContact(), NewPerson());
        Given(
            kernel,
            TestContexts.Default,
            NewOpportunity(Guid.NewGuid()),
            NewOpportunity(erp) with { Name = "ERP rollout", ExpectedCloseDate = new DateOnly(2027, 1, 31) },
            NewOpportunity(Guid.NewGuid(), contactId: PersonP) with { Name = "Support", ExpectedCloseDate = Nov30 },
            new WinOpportunity(Id(), erp, Nov30));
        return kernel;
    }

    private static string[] OpportunityNames(InMemoryKernel kernel, QueryRequest request) =>
        [.. CrmListReads.All<OpportunityListRow>(kernel, CrmReadNames.OpportunityList, request).Select(r => r.Name)];

    [Fact]
    public void LV33_opportunities_search_filter_by_status_range_by_expected_close_and_sort_by_name()
    {
        // [SCENARIO] LV33: "Website rebuild" (15 Dec), "ERP rollout" (31 Jan 2027, won), "Support" (30 Nov).
        var kernel = Opportunities();

        Assert.Equal(["ERP rollout"], OpportunityNames(kernel, CrmListReads.Request(2, q: "erp")));
        Assert.Equal(["ERP rollout"], OpportunityNames(kernel, CrmListReads.Request(2, filters: CrmListReads.Filters(("status", "won")))));
        Assert.Equal(["Website rebuild", "Support"], OpportunityNames(kernel, CrmListReads.Request(2, ranges: CrmListReads.Ranges(("expectedCloseDate", null, new DateOnly(2026, 12, 31))))));
        Assert.Equal(["ERP rollout", "Support", "Website rebuild"], OpportunityNames(kernel, CrmListReads.Request(2, sort: "name")));
        Assert.Equal(["Website rebuild", "Support", "ERP rollout"], OpportunityNames(kernel, CrmListReads.Request(2, sort: "-name")));
        Assert.Equal(["Support", "Website rebuild", "ERP rollout"], OpportunityNames(kernel, CrmListReads.Request(2, sort: "expectedCloseDate")));
    }

    private static readonly Guid CustomerB = new("00000000-0000-4000-8000-0000003640b2");

    /// <summary>
    /// LV34: SQ-1 (Acme OÜ, 5 Nov, valid 30 Nov, declined), SQ-2 revised and issued again as SQ-2/2 (Acme AS, 10 Nov,
    /// valid 20 Nov, sent), SQ-3 (Acme OÜ, 12 Nov, valid 12 Dec, accepted) and a draft without a number (Beta AS, 15 Nov,
    /// valid 15 Dec). Quotes are numbered when issued; Acme OÜ and Acme AS share the name prefix ACM.
    /// </summary>
    private static InMemoryKernel Quotes()
    {
        var sq1 = Guid.NewGuid();
        var sq2 = Guid.NewGuid();
        var sq3 = Guid.NewGuid();
        return NewKernel(
            NewCustomer(CustomerD, "Acme AS"),
            NewCustomer(CustomerB, "Beta AS"),
            new CreateSalesQuote(Id(), sq1, CustomerC, Nov5, Nov30, R27Lines()),
            new CreateSalesQuote(Id(), sq2, CustomerD, new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 20), R27Lines()),
            new CreateSalesQuote(Id(), sq3, CustomerC, new DateOnly(2026, 11, 12), new DateOnly(2026, 12, 12), R27Lines()),
            new CreateSalesQuote(Id(), Guid.NewGuid(), CustomerB, new DateOnly(2026, 11, 15), Dec15, R27Lines()),
            Issue(sq1),
            Issue(sq2),
            Issue(sq3),
            new DeclineSalesQuote(Id(), sq1, new DateOnly(2026, 11, 13)),
            Accept(new DateOnly(2026, 11, 13), sq3),
            new ReviseSalesQuote(Id(), sq2),
            Issue(sq2));
    }

    private static string[] QuoteNumbers(InMemoryKernel kernel, QueryRequest request) =>
        [.. CrmListReads.All<SalesQuoteListRow>(kernel, CrmReadNames.QuoteList, request).Select(r => r.Number ?? "draft")];

    [Fact]
    public void LV34_quotes_filter_by_status_range_by_both_dates_sort_and_search()
    {
        // [SCENARIO] LV34 (see Quotes()). sort=number orders SQ-2/2 by (SQ-, 2, revision 2); sort=customerName by the
        // three-letter prefix, then the number (ADR 0026 item 5), so SQ-2/2 of Acme AS sits between SQ-1 and SQ-3 of Acme OÜ.
        var kernel = Quotes();

        Assert.Equal(["draft", "SQ-3", "SQ-2/2", "SQ-1"], QuoteNumbers(kernel, CrmListReads.Request(2)));
        Assert.Equal(["SQ-2/2"], QuoteNumbers(kernel, CrmListReads.Request(2, filters: CrmListReads.Filters(("status", "sent")))));
        Assert.Equal(["draft"], QuoteNumbers(kernel, CrmListReads.Request(2, filters: CrmListReads.Filters(("status", "draft")))));
        Assert.Equal(["draft", "SQ-3", "SQ-2/2"], QuoteNumbers(kernel, CrmListReads.Request(2, ranges: CrmListReads.Ranges(("quoteDate", new DateOnly(2026, 11, 6), null)))));
        Assert.Equal(["SQ-2/2", "SQ-1"], QuoteNumbers(kernel, CrmListReads.Request(2, ranges: CrmListReads.Ranges(("validUntil", null, Nov30)))));
        Assert.Equal(["SQ-2/2", "SQ-1", "SQ-3", "draft"], QuoteNumbers(kernel, CrmListReads.Request(2, sort: "validUntil")));
        Assert.Equal(["draft", "SQ-1", "SQ-2/2", "SQ-3"], QuoteNumbers(kernel, CrmListReads.Request(2, sort: "number")));
        Assert.Equal(["SQ-3", "SQ-2/2", "SQ-1", "draft"], QuoteNumbers(kernel, CrmListReads.Request(2, sort: "-number")));
        Assert.Equal(["SQ-1"], QuoteNumbers(kernel, CrmListReads.Request(2, q: "sq-1")));
        Assert.Equal(["SQ-2/2"], QuoteNumbers(kernel, CrmListReads.Request(2, q: "sq-2")));
        Assert.Equal(["draft"], QuoteNumbers(kernel, CrmListReads.Request(2, q: "beta")));
        Assert.Equal(["SQ-3", "SQ-2/2", "SQ-1"], QuoteNumbers(kernel, CrmListReads.Request(2, q: "acme")));
        Assert.Equal(["SQ-1", "SQ-2/2", "SQ-3", "draft"], QuoteNumbers(kernel, CrmListReads.Request(2, sort: "customerName")));
        Assert.Equal(["draft", "SQ-3", "SQ-2/2", "SQ-1"], QuoteNumbers(kernel, CrmListReads.Request(2, sort: "-customerName")));
    }

    // ---- LV35: properties -------------------------------------------------------------------------------------------

    private static readonly Guid[] QuoteCustomers = [CustomerC, CustomerD];

    /// <summary>One random step: a quote (customer, date, validity), or issue / accept / decline / revise (and issue again, shown SQ-n/2) the n-th quote.</summary>
    private sealed record QuoteStep(int Kind, int Customer, int Day, int Days, int Target);

    private static readonly Gen<QuoteStep> QuoteSteps =
        Gen.Select(Gen.Int[0, 7], Gen.Int[0, 1], Gen.Int[1, 20], Gen.Int[0, 25], Gen.Int[0, 30], (k, c, d, v, t) => new QuoteStep(k, c, d, v, t));

    private static InMemoryKernel BuildQuotes(QuoteStep[] steps)
    {
        // "acme AS" shares the name prefix ACM with C "Acme OÜ" (sort by prefix, then number), in another case.
        var kernel = NewKernel(NewCustomer(CustomerD, "acme AS"));
        var quotes = new List<Guid>();
        foreach (var step in steps)
        {
            Command command;
            if (step.Kind <= 2 || quotes.Count == 0)
            {
                var id = Guid.NewGuid();
                quotes.Add(id);
                var date = new DateOnly(2026, 11, step.Day);
                command = new CreateSalesQuote(Id(), id, QuoteCustomers[step.Customer], date, date.AddDays(step.Days), [Line(1m, 10m * (step.Day + 1))]);
            }
            else
            {
                var target = quotes[step.Target % quotes.Count];
                command = step.Kind switch
                {
                    3 => Issue(target),
                    4 => Accept(new DateOnly(2026, 11, 28), target),
                    5 => new DeclineSalesQuote(Id(), target, new DateOnly(2026, 11, 28)),
                    _ => new ReviseSalesQuote(Id(), target),
                };

                // 6 and 7 revise a sent, declined or expired quote; 7 issues the revision at once (shown SQ-n/2, crm R36).
                if (step.Kind == 7)
                {
                    _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    command = Issue(target);
                }
            }

            _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        }

        return kernel;
    }

    private static readonly string?[] QuoteSearches = [null, "sq-1", "sq-2", "acme", "as", "zz"];
    private static readonly string?[] QuoteSorts = [null, "number", "-number", "customerName", "-customerName", "quoteDate", "-quoteDate", "validUntil", "-validUntil"];
    private static readonly string?[] QuoteStatuses = [null, "draft", "sent", "accepted", "declined"];

    [Fact]
    public void LV35_any_combination_on_the_quote_list_gives_exactly_the_matching_rows_in_order()
    {
        // [SCENARIO] LV35 for sales.quote-list: search, sort, customer, status and both date ranges.
        var conditions = Gen.Select(Gen.Int[0, 5], Gen.Int[0, 8], Gen.Int[0, 2], Gen.Int[0, 4], Gen.Int[0, 21], Gen.Int[0, 21]);
        Gen.Select(QuoteSteps.Array[1, 14], conditions, Gen.Int[1, 4]).Sample((steps, c, limit) =>
        {
            var (qi, si, ci, sti, from, to) = c;
            var q = QuoteSearches[qi];
            var sort = QuoteSorts[si];
            var customer = ci < 2 ? QuoteCustomers[ci].ToString("D") : null;
            var status = QuoteStatuses[sti];
            DateOnly? quoteFrom = from == 0 ? null : new DateOnly(2026, 11, from);
            DateOnly? validTo = to == 0 ? null : new DateOnly(2026, 11, 9 + to);
            var kernel = BuildQuotes(steps);

            var all = CrmListReads.All<SalesQuoteListRow>(kernel, CrmReadNames.QuoteList, CrmListReads.Request(QueryDefinition.MaxLimit));
            Comparison<SalesQuoteListRow> byNumber = (a, b) => CrmListReads.Numbers(a.Number, b.Number) is var n && n != 0 ? n : string.CompareOrdinal(a.Id, b.Id);
            Assert.Equal(CrmListReads.Sorted(all, (a, b) => a.QuoteDate.CompareTo(b.QuoteDate), byNumber, descending: true).Select(r => r.Id), all.Select(r => r.Id));
            var kept = all.Where(r =>
                CrmListReads.Matches(q, r.Number, r.CustomerName)
                && (customer is null || r.CustomerId == customer)
                && (status is null || r.Status == status)
                && (quoteFrom is null || r.QuoteDate >= quoteFrom)
                && (validTo is null || r.ValidUntil <= validTo)).ToList();
            var expected = sort is null ? kept : CrmListReads.Sorted(
                kept,
                sort.TrimStart('-') switch
                {
                    "number" => (a, b) => 0,
                    "customerName" => (a, b) => CrmListReads.NamePrefixes(a.CustomerName, b.CustomerName),
                    "quoteDate" => (a, b) => a.QuoteDate.CompareTo(b.QuoteDate),
                    _ => (a, b) => a.ValidUntil.CompareTo(b.ValidUntil),
                },
                byNumber,
                sort.StartsWith('-'));

            var got = CrmListReads.All<SalesQuoteListRow>(
                kernel,
                CrmReadNames.QuoteList,
                CrmListReads.Request(limit, q, sort, CrmListReads.Filters(("customerId", customer), ("status", status)), CrmListReads.Ranges(("quoteDate", quoteFrom, null), ("validUntil", null, validTo))));

            Assert.Equal(expected.Select(r => r.Id), got.Select(r => r.Id));
        }, iter: 150);
    }

    /// <summary>One random step: an opportunity (contact, close date, name), or win / lose the n-th one.</summary>
    private sealed record OpportunityStep(int Kind, int Contact, int Day, int Name, int Target);

    private static readonly string[] OpportunityNamesPool = ["Website rebuild", "ERP rollout", "support", "Öko kampaania", "Audit"];
    private static readonly Guid[] OpportunityContacts = [ContactK, PersonP];

    private static InMemoryKernel BuildOpportunities(OpportunityStep[] steps)
    {
        var kernel = NewKernel(NewCompanyContact(), NewPerson());
        var opportunities = new List<Guid>();
        foreach (var step in steps)
        {
            Command command;
            if (step.Kind <= 2 || opportunities.Count == 0)
            {
                var id = Guid.NewGuid();
                opportunities.Add(id);
                command = NewOpportunity(id, contactId: OpportunityContacts[step.Contact]) with { Name = OpportunityNamesPool[step.Name], ExpectedCloseDate = new DateOnly(2026, 12, step.Day) };
            }
            else
            {
                var target = opportunities[step.Target % opportunities.Count];
                command = step.Kind == 3 ? new WinOpportunity(Id(), target, Nov30) : new LoseOpportunity(Id(), target, Nov30, "Price");
            }

            _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        }

        return kernel;
    }

    private static readonly string?[] OpportunitySearches = [null, "erp", "support", "mari", "põhja", "öko", "zz"];
    private static readonly string?[] OpportunitySorts = [null, "name", "-name", "expectedCloseDate", "-expectedCloseDate"];
    private static readonly string?[] OpportunityStatuses = [null, "open", "won", "lost"];

    [Fact]
    public void LV35_any_combination_on_the_opportunity_list_gives_exactly_the_matching_rows_in_order()
    {
        // [SCENARIO] LV35 for crm.opportunity-list: search (name, contact), sort, contact, status and an expected close range.
        var conditions = Gen.Select(Gen.Int[0, 6], Gen.Int[0, 4], Gen.Int[0, 2], Gen.Int[0, 3], Gen.Int[0, 28], Gen.Int[0, 28]);
        Gen.Select(Gen.Select(Gen.Int[0, 4], Gen.Int[0, 1], Gen.Int[1, 28], Gen.Int[0, 4], Gen.Int[0, 20], (k, c, d, n, t) => new OpportunityStep(k, c, d, n, t)).Array[1, 12], conditions, Gen.Int[1, 4])
            .Sample((steps, c, limit) =>
            {
                var (qi, si, ci, sti, from, to) = c;
                var q = OpportunitySearches[qi];
                var sort = OpportunitySorts[si];
                var contact = ci < 2 ? OpportunityContacts[ci].ToString("D") : null;
                var status = OpportunityStatuses[sti];
                DateOnly? closeFrom = from == 0 ? null : new DateOnly(2026, 12, from);
                DateOnly? closeTo = to == 0 ? null : new DateOnly(2026, 12, to);
                var kernel = BuildOpportunities(steps);

                var all = CrmListReads.All<OpportunityListRow>(kernel, CrmReadNames.OpportunityList, CrmListReads.Request(QueryDefinition.MaxLimit));
                Comparison<OpportunityListRow> byId = (a, b) => string.CompareOrdinal(a.Id, b.Id);

                // The default order (ADR 0015 item 8, review m8): latest expected close first, then name A to Z (upper-cased,
                // ordinal, as m8), then id. sort=-expectedCloseDate is that order and sort=expectedCloseDate its exact reverse.
                Comparison<OpportunityListRow> latestFirst = (a, b) =>
                    b.ExpectedCloseDate.CompareTo(a.ExpectedCloseDate) is var d && d != 0 ? d
                    : CrmListReads.Names(a.Name, b.Name) is var n && n != 0 ? n
                    : byId(a, b);
                Assert.Equal(CrmListReads.Sorted(all, latestFirst, byId, descending: false).Select(r => r.Id), all.Select(r => r.Id));
                var kept = all.Where(r =>
                    CrmListReads.Matches(q, r.Name, r.ContactName)
                    && (contact is null || r.ContactId == contact)
                    && (status is null || r.Status == status)
                    && (closeFrom is null || r.ExpectedCloseDate >= closeFrom)
                    && (closeTo is null || r.ExpectedCloseDate <= closeTo)).ToList();
                var expected = sort switch
                {
                    null => kept,
                    "name" or "-name" => CrmListReads.Sorted(kept, (a, b) => CrmListReads.Names(a.Name, b.Name), byId, sort.StartsWith('-')),
                    "-expectedCloseDate" => CrmListReads.Sorted(kept, latestFirst, byId, descending: false),
                    _ => CrmListReads.Sorted(kept, latestFirst, byId, descending: true),
                };

                var got = CrmListReads.All<OpportunityListRow>(
                    kernel,
                    CrmReadNames.OpportunityList,
                    CrmListReads.Request(limit, q, sort, CrmListReads.Filters(("contactId", contact), ("status", status)), CrmListReads.Ranges(("expectedCloseDate", closeFrom, closeTo))));

                Assert.Equal(expected.Select(r => r.Id), got.Select(r => r.Id));
            }, iter: 60);
    }
}

/// <summary>600 issued quotes (SQ-1 … SQ-600) to Acme OÜ, Beta AS and Acme AS in turn (two share the prefix ACM), dated over 30 days, valid 1-40 days; seeded once.</summary>
public sealed class SixHundredQuotes
{
    public static readonly Guid CustomerG = new("00000000-0000-4000-8000-00000000c0f1");

    public SixHundredQuotes()
    {
        var commands = new List<Command> { NewCustomer(CustomerD, "Beta AS"), NewCustomer(CustomerG, "Acme AS") };
        Guid[] customers = [CustomerC, CustomerD, CustomerG];
        for (var i = 0; i < 600; i++)
        {
            var date = new DateOnly(2026, 11, 1 + (i % 30));
            var quote = Guid.NewGuid();
            commands.Add(new CreateSalesQuote(Id(), quote, customers[i % 3], date, date.AddDays(1 + (i * 7 % 40)), [Line(1m, 10m)]));
            commands.Add(Issue(quote));
        }

        Kernel = NewKernel([.. commands]);
        All = CrmListReads.All<SalesQuoteListRow>(Kernel, CrmReadNames.QuoteList, CrmListReads.Request(QueryDefinition.MaxLimit));
    }

    public InMemoryKernel Kernel { get; }

    public List<SalesQuoteListRow> All { get; }
}

/// <summary>docs/specs/list-usability-2.md LV36 (#364): each quote sort is a partition of the quote index, so its first page reads O(page).</summary>
public sealed class ListUsabilityQuoteScaleTests(SixHundredQuotes data) : IClassFixture<SixHundredQuotes>
{
    private const int Limit = 20;

    [Theory]
    [InlineData("customerName")]
    [InlineData("-customerName")]
    [InlineData("validUntil")]
    [InlineData("-validUntil")]
    [InlineData("number")]
    public async Task LV36_the_first_page_of_a_quote_sort_is_the_right_rows_and_reads_only_the_page(string sort)
    {
        Assert.Equal(600, data.All.Count);
        Comparison<SalesQuoteListRow> byColumn = sort.TrimStart('-') switch
        {
            "customerName" => (a, b) => CrmListReads.NamePrefixes(a.CustomerName, b.CustomerName),
            "validUntil" => (a, b) => a.ValidUntil.CompareTo(b.ValidUntil),
            _ => (a, b) => 0,
        };
        var expected = CrmListReads.Sorted(data.All, byColumn, (a, b) => CrmListReads.Numbers(a.Number, b.Number), sort.StartsWith('-')).Take(Limit).Select(r => r.Number);

        var (rows, next, read) = await CrmListReads.FirstPageAsync<SalesQuoteListRow>(data.Kernel, CrmReadNames.QuoteList, CrmListReads.Request(Limit, sort: sort));

        Assert.Equal(expected, rows.Select(r => r.Number));
        Assert.NotNull(next);
        Assert.True(read <= PagedReadProbe.Bound(Limit), $"sort={sort} read {read} states");
    }
}
