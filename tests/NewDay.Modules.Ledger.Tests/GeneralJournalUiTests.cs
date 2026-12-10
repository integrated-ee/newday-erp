using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Reads of docs/specs/general-journal-ui.md (#363) on the in-memory kernel. The new query, record and row members do not
/// exist yet, so the tests reach them by their contract names and read rows and records as the wire shows them
/// (<see cref="KernelJson"/>, camelCase): what REST, MCP and the web app get, not a C# type the implementer has to match.
/// </summary>
internal static class JournalReads
{
    public const string List = "journal.list";
    public const string Entity = "general-journal";
    public const string AccountLines = "account.journal-line-list";

    public static ReadScope Scope(InMemoryKernel kernel, IStateStore? store = null, CompanyId? company = null) =>
        new(TestContexts.Default.Tenant, company ?? Company, store ?? kernel, kernel, kernel.Explainer());

    public static QueryDefinition Query(InMemoryKernel kernel, string name) =>
        kernel.Catalog.Queries.SingleOrDefault(q => q.Name == name)
        ?? throw new Xunit.Sdk.XunitException($"No query '{name}' is registered (spec general-journal-ui §1, §4); there are {string.Join(", ", kernel.Catalog.Queries.Select(q => q.Name))}.");

    public static RecordReadDefinition Record(InMemoryKernel kernel) =>
        kernel.Catalog.RecordReads.SingleOrDefault(r => r.Entity == Entity)
        ?? throw new Xunit.Sdk.XunitException($"No record '{Entity}' is registered (spec general-journal-ui §2).");

    /// <summary>A request with the list-usability members.</summary>
    public static QueryRequest Request(
        int limit = 100,
        string? after = null,
        string? q = null,
        string? sort = null,
        string? status = null,
        DateOnly? from = null,
        DateOnly? to = null,
        string? account = null)
    {
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (status is not null)
        {
            filters["status"] = status;
        }

        if (account is not null)
        {
            filters["account"] = account;
        }

        return new QueryRequest(filters, after, limit)
        {
            Search = q,
            Sort = sort is null ? null : QuerySort.Parse(sort),
            Ranges = from is null && to is null
                ? new Dictionary<string, QueryRange>(StringComparer.Ordinal)
                : new Dictionary<string, QueryRange>(StringComparer.Ordinal) { ["postingDate"] = new(from, to) },
        };
    }

    public static Task<QueryPage> PageAsync(InMemoryKernel kernel, string query, QueryRequest request, IStateStore? store = null, CompanyId? company = null) =>
        Query(kernel, query).Read(Scope(kernel, store, company), request, Ct);

    /// <summary>Every page through the cursors, as wire rows; with <paramref name="bounded"/> each page must read O(page).</summary>
    public static async Task<List<JsonElement>> AllAsync(InMemoryKernel kernel, string query, QueryRequest request, bool bounded = false, CompanyId? company = null)
    {
        var store = new CountingStateStore(kernel);
        var rows = new List<JsonElement>();
        var next = request;
        for (var guard = 0; guard < 10_000; guard++)
        {
            store.Reset();
            var page = await PageAsync(kernel, query, next, store, company);
            if (bounded)
            {
                Assert.True(store.StatesRead <= Bound(request.Limit), $"{query}: a page of {request.Limit} read {store.StatesRead} states (paged-read-models: at most {Bound(request.Limit)}).");
            }

            Assert.True(page.Rows.Count <= request.Limit, $"{query}: a page of limit {request.Limit} had {page.Rows.Count} rows.");
            rows.AddRange(page.Rows.Select(Wire));
            if (page.Next is null)
            {
                return rows;
            }

            next = next with { After = page.Next };
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    public static async Task<JsonElement?> RecordAsync(InMemoryKernel kernel, string id, CompanyId? company = null)
    {
        var snapshot = await Record(kernel).Read(Scope(kernel, null, company), id, Ct);
        return snapshot is null ? null : Wire(snapshot.Values);
    }

    /// <summary>The O(page) bound of docs/specs/paged-read-models.md: 4 × (n + 1) + 20 states for a page of n.</summary>
    public static int Bound(int limit) => (4 * (limit + 1)) + 20;

    public static JsonElement Wire(object value)
    {
        using var document = JsonDocument.Parse(KernelJson.Serialize(value));
        return document.RootElement.Clone();
    }

    /// <summary>A member of a wire object; fails when the member is missing (null is a value).</summary>
    public static JsonElement Member(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value : throw new Xunit.Sdk.XunitException($"The row or record has no '{name}': {e}");

    public static string? Text(JsonElement e, string name) => Member(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static bool IsNull(JsonElement e, string name) => Member(e, name).ValueKind == JsonValueKind.Null;

    public static decimal Amount(JsonElement e, string name) =>
        Member(e, name) is { ValueKind: JsonValueKind.Number } v
            ? v.GetDecimal()
            : decimal.Parse(Text(e, name) ?? throw new Xunit.Sdk.XunitException($"'{name}' is not an amount: {e}"), NumberStyles.Number, CultureInfo.InvariantCulture);

    public static string[] Numbers(IEnumerable<JsonElement> rows) => [.. rows.Select(r => Text(r, "number")!)];

    public static int NumberOf(string journalNo) => int.Parse(journalNo[(journalNo.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// The examples of docs/specs/general-journal-ui.md: GJ-1 … GJ-12 posted in number order, each 4100 +100.00 × n /
/// 2000 −100.00 × n, on dates where number order is not date order (GJ-9 and GJ-10 share 30 Nov; GJ-12 is 2 Nov).
/// </summary>
internal static class JournalExamples
{
    public static readonly (DateOnly Date, string Description)[] Journals =
    [
        (Oct(25), "October rent accrual"),
        (Oct(31), "Office supplies correction"),
        (Nov(1), "Rent reclassification"),
        (Nov(5), "Bank fee correction"),
        (Nov(5), "Loan interest accrual"),
        (Nov(10), "Parent company recharge"),
        (Nov(15), "Insurance prepayment"),
        (Nov(20), "Depreciation November"),
        (Nov(30), "Bonus accrual"),
        (Nov(30), "November rent accrual"),
        (Dec(1), "December opening correction"),
        (Nov(2), "Fuel cards"),
    ];

    public static readonly string[] NewestFirst = ["GJ-11", "GJ-10", "GJ-9", "GJ-8", "GJ-7", "GJ-6", "GJ-5", "GJ-4", "GJ-12", "GJ-3", "GJ-2", "GJ-1"];

    public static PostJournal Posting(int n) =>
        new(Id(), Journals[n - 1].Date, Journals[n - 1].Description, [L(Expenses, 100.00m * n), L(Loans, -100.00m * n)]);

    public static InMemoryKernel Kernel(params Command[] more) =>
        NewKernel([.. Enumerable.Range(1, Journals.Length).Select(n => (Command)Posting(n)), .. more]);
}

/// <summary>docs/specs/general-journal-ui.md §1: the list of general journals (<c>journal.list</c>).</summary>
public sealed class GeneralJournalListTests
{
    private static async Task<string[]> NumbersAsync(InMemoryKernel kernel, QueryRequest request) =>
        JournalReads.Numbers(await JournalReads.AllAsync(kernel, JournalReads.List, request));

    [Fact]
    public void GJU1_the_list_is_a_query_of_general_journal_rows_with_search_sort_status_and_a_posting_date_range()
    {
        // [SCENARIO] GJU1 on the catalog: the row type declares what the screen may ask for (list-usability §1).
        var query = JournalReads.Query(NewKernel(), JournalReads.List);

        Assert.Equal(JournalReads.Entity, query.Entity);
        Assert.Equal(["number", "description"], query.Searchable);
        Assert.Equal(["number", "postingDate"], query.Sortable);
        Assert.Equal(new QuerySort("postingDate", true), query.DefaultSort);
        // Amended by recurring-journal-ui RJ26 (#366): a template's posted journals are journal.list filtered by recurringCode.
        Assert.Equal(["status", "recurringCode"], query.Filters);
        Assert.Equal(["postingDate"], query.Ranges);
    }

    [Fact]
    public async Task GJU2_the_journals_come_newest_first_with_their_number_date_description_total_and_status()
    {
        // [SCENARIO] GJU2: GJ-10 before GJ-9 on the same date (number order, not text order); GJ-12 by its date.
        var kernel = JournalExamples.Kernel();

        var rows = await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request());

        Assert.Equal(JournalExamples.NewestFirst, JournalReads.Numbers(rows));
        var gj1 = rows.Single(r => JournalReads.Text(r, "number") == "GJ-1");
        Assert.Equal("GJ-1", JournalReads.Text(gj1, "id"));
        Assert.Equal("2026-10-25", JournalReads.Text(gj1, "postingDate"));
        Assert.Equal("October rent accrual", JournalReads.Text(gj1, "description"));
        Assert.Equal(100.00m, JournalReads.Amount(gj1, "total"));
        Assert.Equal("posted", JournalReads.Text(gj1, "status"));
        Assert.True(JournalReads.IsNull(gj1, "reverseOn"), "GJ-1 does not reverse itself.");
        Assert.True(JournalReads.IsNull(gj1, "reversedOn"), "GJ-1 is not reversed.");
        Assert.True(JournalReads.IsNull(gj1, "recurringCode"), "GJ-1 was not posted from a template.");
        Assert.Equal(1200.00m, JournalReads.Amount(rows.Single(r => JournalReads.Text(r, "number") == "GJ-12"), "total"));
    }

    [Theory]
    [InlineData("rent", new[] { "GJ-10", "GJ-3", "GJ-1" })]
    [InlineData("RENT", new[] { "GJ-10", "GJ-3", "GJ-1" })]
    [InlineData("accrual", new[] { "GJ-10", "GJ-9", "GJ-5", "GJ-1" })]
    [InlineData("gj-1", new[] { "GJ-11", "GJ-10", "GJ-12", "GJ-1" })]
    [InlineData("ent", new string[0])]
    [InlineData("parent", new[] { "GJ-6" })]
    public async Task GJU3_search_matches_word_starts_of_the_number_and_the_description_newest_first(string q, string[] expected)
    {
        // [SCENARIO] GJU3: "Parent company recharge" is not found by "rent" (not a word start), as LU10.
        var kernel = JournalExamples.Kernel();

        Assert.Equal(expected, await NumbersAsync(kernel, JournalReads.Request(q: q)));
    }

    [Fact]
    public async Task GJU4_a_posting_date_range_includes_both_ends_and_either_end_may_be_left_out()
    {
        // [SCENARIO] GJU4
        var kernel = JournalExamples.Kernel();

        Assert.Equal(["GJ-10", "GJ-9", "GJ-8", "GJ-7", "GJ-6", "GJ-5", "GJ-4", "GJ-12", "GJ-3"], await NumbersAsync(kernel, JournalReads.Request(from: Nov(1), to: Nov30)));
        Assert.Equal(["GJ-11", "GJ-10", "GJ-9"], await NumbersAsync(kernel, JournalReads.Request(from: Nov30)));
        Assert.Equal(["GJ-2", "GJ-1"], await NumbersAsync(kernel, JournalReads.Request(to: Oct(31))));
        Assert.Empty(await NumbersAsync(kernel, JournalReads.Request(from: Dec1, to: Nov30)));
    }

    [Fact]
    public async Task GJU5_a_reversed_journal_is_listed_under_status_reversed_with_its_reversal_date_in_the_same_commit()
    {
        // [SCENARIO] GJU5
        var kernel = JournalExamples.Kernel();
        _ = Run(kernel, new ReverseJournal(Id(), "GJ-2", Nov30));

        var reversed = await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request(status: "reversed"));
        var posted = await NumbersAsync(kernel, JournalReads.Request(status: "posted"));
        var all = await NumbersAsync(kernel, JournalReads.Request());

        var gj2 = Assert.Single(reversed);
        Assert.Equal("GJ-2", JournalReads.Text(gj2, "number"));
        Assert.Equal("reversed", JournalReads.Text(gj2, "status"));
        Assert.Equal("2026-11-30", JournalReads.Text(gj2, "reversedOn"));
        Assert.Equal(200.00m, JournalReads.Amount(gj2, "total"));
        Assert.Equal(JournalExamples.NewestFirst.Where(n => n != "GJ-2").ToArray(), posted);
        Assert.Equal(JournalExamples.NewestFirst, all);
    }

    [Fact]
    public async Task GJU6_sort_by_number_is_number_order_and_minus_is_its_exact_reverse_postingDate_ascending_reverses_the_default()
    {
        // [SCENARIO] GJU6
        var kernel = JournalExamples.Kernel();
        var numberOrder = Enumerable.Range(1, 12).Select(n => $"GJ-{n}").ToArray();

        Assert.Equal(numberOrder, await NumbersAsync(kernel, JournalReads.Request(sort: "number")));
        Assert.Equal(numberOrder.Reverse().ToArray(), await NumbersAsync(kernel, JournalReads.Request(sort: "-number")));
        Assert.Equal(JournalExamples.NewestFirst.Reverse().ToArray(), await NumbersAsync(kernel, JournalReads.Request(sort: "postingDate")));
        Assert.Equal(JournalExamples.NewestFirst, await NumbersAsync(kernel, JournalReads.Request(sort: "-postingDate")));
    }

    [Fact]
    public async Task GJU7_a_journal_that_reverses_itself_shows_its_reversal_date_and_stays_posted()
    {
        // [SCENARIO] GJU7: month-end G11's automatic reversal is not a journal.reverse.
        var kernel = NewKernel(RentAccrual(reverseOn: Dec1));

        var row = Assert.Single(await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request()));

        Assert.Equal("2026-12-01", JournalReads.Text(row, "reverseOn"));
        Assert.Equal("posted", JournalReads.Text(row, "status"));
        Assert.True(JournalReads.IsNull(row, "reversedOn"));
        Assert.Equal(500.00m, JournalReads.Amount(row, "total"));
    }

    [Fact]
    public async Task GJU8_a_journal_posted_from_a_template_shows_the_template_code()
    {
        // [SCENARIO] GJU8
        var kernel = NewKernel(RentTemplate(), PostRent(Dec1));

        var row = Assert.Single(await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request()));

        Assert.Equal(("GJ-1", "Office rent", "RENT"), (JournalReads.Text(row, "number"), JournalReads.Text(row, "description"), JournalReads.Text(row, "recurringCode")));
    }

    [Fact]
    public async Task GJU9_230_journals_page_100_100_30_each_once_newest_first_and_each_page_reads_O_page()
    {
        // [SCENARIO] GJU9: a list index, not the category read whole (paged-read-models L20).
        var dates = Enumerable.Range(0, 230).Select(i => Nov(1 + (i * 7 % 30))).ToArray();
        var kernel = NewKernel([.. dates.Select((d, i) => (Command)new PostJournal(Id(), d, $"Journal {i + 1}", [L(Expenses, 1.00m), L(Loans, -1.00m)]))]);
        var expected = dates
            .Select((d, i) => (No: $"GJ-{i + 1}", Date: d, N: i + 1))
            .OrderByDescending(x => x.Date).ThenByDescending(x => x.N)
            .Select(x => x.No)
            .ToArray();

        var store = new CountingStateStore(kernel);
        var sizes = new List<int>();
        var rows = new List<JsonElement>();
        string? after = null;
        do
        {
            store.Reset();
            var page = await JournalReads.PageAsync(kernel, JournalReads.List, JournalReads.Request(limit: 100, after: after), store);
            Assert.True(store.StatesRead <= JournalReads.Bound(100), $"a page of 100 read {store.StatesRead} states.");
            sizes.Add(page.Rows.Count);
            rows.AddRange(page.Rows.Select(JournalReads.Wire));
            after = page.Next;
        }
        while (after is not null && sizes.Count < 10);

        Assert.Equal([100, 100, 30], sizes);
        Assert.Equal(expected, JournalReads.Numbers(rows));
    }

    [Fact]
    public async Task GJU10_each_company_sees_only_its_own_journals()
    {
        // [SCENARIO] GJU10
        var kernel = NewKernel(RentAccrual());
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };
        foreach (var command in new Command[]
        {
            new CreateCompany(Id(), other.Company.Value, "Teine OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
            Journal(Expenses, Loans, 10.00m, Nov(3), "Other company's first"),
            Journal(Expenses, Loans, 20.00m, Nov(4), "Other company's second"),
        })
        {
            var result = kernel.Execute(other, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        var ours = await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request());
        var theirs = await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request(), company: other.Company);

        Assert.Equal(["November rent accrual"], ours.Select(r => JournalReads.Text(r, "description")).ToArray());
        Assert.Equal(["Other company's second", "Other company's first"], theirs.Select(r => JournalReads.Text(r, "description")).ToArray());
    }

    [Fact]
    public async Task GJU11_a_simulated_journal_is_never_listed()
    {
        // [SCENARIO] GJU11: simulate writes no index entry (paged-read-models L2).
        var kernel = JournalExamples.Kernel();
        var before = JsonSerializer.Serialize(await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request()));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(RentAccrual()));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.NotEmpty(simulated.JournalEntries);

        Assert.Equal(before, JsonSerializer.Serialize(await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request())));
        Assert.Equal(12, JournalReads.Numbers(await JournalReads.AllAsync(kernel, JournalReads.List, JournalReads.Request())).Length);
    }
}

/// <summary>docs/specs/general-journal-ui.md §2: the journal record (<c>general-journal</c>).</summary>
public sealed class GeneralJournalRecordTests
{
    private static readonly DimensionValueRef Sales = new("DEPT", "SALES");

    private static Command[] Departments() =>
    [
        new CreateDimension(Id(), "DEPT", "Department"),
        new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"),
        new SetGlobalDimensions(Id(), "DEPT", null, null, null),
    ];

    private static PostJournal G1WithDepartment() =>
        new(Id(), Nov30, "November rent accrual", [L(Expenses, 500.00m, "Office rent", Sales), L(Loans, -500.00m)]);

    private static string NameOf(InMemoryKernel kernel, string account) =>
        kernel.State<AccountState>(FinanceStreams.Account(Company, account))?.Name ?? throw new InvalidOperationException($"No account {account}.");

    private static JsonElement[] Lines(JsonElement record) => [.. JournalReads.Member(record, "lines").EnumerateArray()];

    private static async Task<JsonElement> ReadAsync(InMemoryKernel kernel, string id) =>
        await JournalReads.RecordAsync(kernel, id) ?? throw new Xunit.Sdk.XunitException($"general-journal/{id} has no record.");

    [Fact]
    public async Task GJU20_the_record_shows_the_journal_and_its_lines_with_account_number_and_name_debit_credit_text_and_dimensions()
    {
        // [SCENARIO] GJU20: month-end G1 with DEPT=SALES on the 4100 line.
        var kernel = NewKernel([.. Departments(), G1WithDepartment()]);

        var snapshot = await JournalReads.Record(kernel).Read(JournalReads.Scope(kernel), "GJ-1", Ct);
        Assert.NotNull(snapshot);
        Assert.Equal(LedgerStreams.Journal(Company, "GJ-1"), snapshot.Stream);
        var record = JournalReads.Wire(snapshot.Values);

        Assert.Equal("GJ-1", JournalReads.Text(record, "number"));
        Assert.Equal("posted", JournalReads.Text(record, "status"));
        Assert.Equal("2026-11-30", JournalReads.Text(record, "postingDate"));
        Assert.Equal("November rent accrual", JournalReads.Text(record, "description"));
        Assert.Equal(500.00m, JournalReads.Amount(record, "total"));
        Assert.True(JournalReads.IsNull(record, "reverseOn"));
        Assert.True(JournalReads.IsNull(record, "reversedOn"));
        Assert.True(JournalReads.IsNull(record, "recurringCode"));

        var lines = Lines(record);
        Assert.Equal(2, lines.Length);
        Assert.Equal(1, JournalReads.Member(lines[0], "lineNo").GetInt32());
        Assert.Equal(("4100", NameOf(kernel, Expenses), "Office rent"), (JournalReads.Text(lines[0], "account"), JournalReads.Text(lines[0], "accountName"), JournalReads.Text(lines[0], "description")));
        Assert.Equal((500.00m, 0m), (JournalReads.Amount(lines[0], "debit"), JournalReads.Amount(lines[0], "credit")));
        Assert.Equal("DEPT=SALES", JournalReads.Text(lines[0], "dimensions"));

        Assert.Equal(2, JournalReads.Member(lines[1], "lineNo").GetInt32());
        Assert.Equal(("2000", NameOf(kernel, Loans)), (JournalReads.Text(lines[1], "account"), JournalReads.Text(lines[1], "accountName")));
        Assert.Equal("November rent accrual", JournalReads.Text(lines[1], "description"));
        Assert.Equal((0m, 500.00m), (JournalReads.Amount(lines[1], "debit"), JournalReads.Amount(lines[1], "credit")));
        Assert.True(JournalReads.IsNull(lines[1], "dimensions"), "a line without dimensions shows none");
    }

    [Fact]
    public async Task GJU20_two_dimensions_on_a_line_are_one_text_in_the_order_given()
    {
        var kernel = NewKernel(
        [
            .. Departments(),
            new CreateDimension(Id(), "PROJECT", "Project"),
            new CreateDimensionValue(Id(), "PROJECT", "WEB", "Web shop"),
            new PostJournal(Id(), Nov30, "Split", [L(Expenses, 10.00m, null, Sales, new DimensionValueRef("PROJECT", "WEB")), L(Loans, -10.00m)]),
        ]);

        var record = await ReadAsync(kernel, "GJ-1");

        Assert.Equal("DEPT=SALES, PROJECT=WEB", JournalReads.Text(Lines(record)[0], "dimensions"));
    }

    [Fact]
    public async Task GJU21_after_journal_reverse_the_record_is_reversed_with_its_date_and_unchanged_lines()
    {
        // [SCENARIO] GJU21
        var kernel = NewKernel([.. Departments(), G1WithDepartment()]);
        var before = await JournalReads.Record(kernel).Read(JournalReads.Scope(kernel), "GJ-1", Ct);
        _ = Run(kernel, new ReverseJournal(Id(), "GJ-1", Nov30));

        var after = await JournalReads.Record(kernel).Read(JournalReads.Scope(kernel), "GJ-1", Ct);
        Assert.NotNull(before);
        Assert.NotNull(after);
        var record = JournalReads.Wire(after.Values);

        Assert.Equal("reversed", JournalReads.Text(record, "status"));
        Assert.Equal("2026-11-30", JournalReads.Text(record, "reversedOn"));
        Assert.Equal("2026-11-30", JournalReads.Text(record, "postingDate"));
        Assert.Equal(500.00m, JournalReads.Amount(record, "total"));
        Assert.Equal(
            JsonSerializer.Serialize(JournalReads.Member(JournalReads.Wire(before.Values), "lines")),
            JsonSerializer.Serialize(JournalReads.Member(record, "lines")));
        Assert.True(after.Version > before.Version, "the record's version moves on with JournalReversed (its History).");
    }

    [Fact]
    public void GJU22_the_record_is_numbered_by_its_number_has_a_status_tag_entries_history_and_one_Reverse_action()
    {
        // [SCENARIO] GJU22
        var record = JournalReads.Record(NewKernel());

        Assert.Equal(LedgerStreams.JournalCategory, record.Category);
        Assert.Equal(("number", "number", "status"), (record.TitleField, record.NumberField, record.StatusField));
        Assert.True(record.Journal, "the record shows the entries of its document number (explain).");
        Assert.True(record.History);
        Assert.Null(record.Restore);

        var reverse = Assert.Single(record.Actions);
        Assert.Equal("journal.reverse", reverse.Command);
        Assert.Equal(
            new Dictionary<string, string> { ["journalNo"] = "$self", ["postingDate"] = "$today" },
            reverse.Prefill.ToDictionary(p => p.Key, p => p.Value));
        Assert.NotNull(reverse.Labels);
        Assert.Equal(("Reverse", "Storneeri"), (reverse.Labels["en"], reverse.Labels["et"]));
        Assert.Equal(("status", "posted"), (reverse.WhenField, reverse.WhenEquals));
    }

    [Fact]
    public async Task GJU23_an_unknown_number_or_another_companys_journal_has_no_record()
    {
        // [SCENARIO] GJU23
        var kernel = NewKernel();
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };
        foreach (var command in new Command[]
        {
            new CreateCompany(Id(), other.Company.Value, "Teine OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
            RentAccrual(),
        })
        {
            var result = kernel.Execute(other, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        Assert.NotNull(await JournalReads.RecordAsync(kernel, "GJ-1", other.Company));
        Assert.Null(await JournalReads.RecordAsync(kernel, "GJ-1"));
        Assert.Null(await JournalReads.RecordAsync(kernel, "GJ-9", other.Company));
    }

    [Fact]
    public async Task GJU24_a_line_shows_the_account_name_as_it_stood_when_the_journal_was_posted()
    {
        // [SCENARIO] GJU24 (ADR 0013, as the entries section shows it).
        var kernel = NewKernel(RentAccrual());
        var nameWhenPosted = NameOf(kernel, Expenses);
        _ = Run(kernel, new UpdateAccount(Id(), Expenses, Name: "Renamed operating expenses"));

        var line = Lines(await ReadAsync(kernel, "GJ-1"))[0];

        Assert.NotEqual("Renamed operating expenses", nameWhenPosted);
        Assert.Equal(nameWhenPosted, JournalReads.Text(line, "accountName"));
    }

    [Fact]
    public async Task GJU25_a_self_reversing_journal_shows_its_reversal_date_and_a_recurring_one_its_template()
    {
        // [SCENARIO] GJU25
        var kernel = NewKernel(RentAccrual(reverseOn: Dec1), RentTemplate(), PostRent(Dec1));

        var selfReversing = await ReadAsync(kernel, "GJ-1");
        var recurring = await ReadAsync(kernel, "GJ-2");

        Assert.Equal(("2026-12-01", "posted"), (JournalReads.Text(selfReversing, "reverseOn"), JournalReads.Text(selfReversing, "status")));
        Assert.Equal(("RENT", "Office rent"), (JournalReads.Text(recurring, "recurringCode"), JournalReads.Text(recurring, "description")));
        Assert.Equal(["Office rent", "Office rent"], Lines(recurring).Select(l => JournalReads.Text(l, "description")).ToArray());
    }
}

/// <summary>docs/specs/general-journal-ui.md §4: an account's G/L entries name the record of the document that posted them.</summary>
public sealed class AccountEntrySourceTests
{
    private static async Task<List<JsonElement>> LinesAsync(InMemoryKernel kernel, string account) =>
        await JournalReads.AllAsync(kernel, JournalReads.AccountLines, JournalReads.Request(limit: 50, account: account));

    private static (string? Document, string? Entity, string? Id)[] Sources(IEnumerable<JsonElement> rows) =>
        [.. rows.Select(r => (JournalReads.Text(r, "documentNo"), JournalReads.Text(r, "sourceEntity"), JournalReads.Text(r, "sourceId")))];

    [Fact]
    public async Task GJU50_invoice_credit_memo_and_journal_lines_name_their_source_record_newest_first()
    {
        // [SCENARIO] GJU50: the first event of the posting command on a record type's stream, as landing (ui-polish U50).
        var kernel = NewKernel(
            NewCustomer(),
            SalesInvoice(currency: null, postingDate: Nov(5)),
            new PostSalesCreditMemo(Id(), "SI-1", Nov(6)),
            RentAccrual(),
            new ReverseJournal(Id(), "GJ-1", Nov30));

        Assert.Equal(
            [("SC-1", "sales-credit-memo", "SC-1"), ("SI-1", "sales-invoice", "SI-1")],
            Sources(await LinesAsync(kernel, Receivables)));
        Assert.Equal(
            [("GJ-1", "general-journal", "GJ-1"), ("GJ-1", "general-journal", "GJ-1")],
            Sources(await LinesAsync(kernel, Expenses)));
    }

    [Fact]
    public async Task GJU51_a_revaluation_names_no_record_so_its_lines_have_no_source()
    {
        // [SCENARIO] GJU51: RV-1 has no record yet ("Not in this change"); SI-1 still links.
        var kernel = NewKernel(NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Nov(1), 0.92m), UsdRate(Nov30, 0.95m), SalesInvoice(), new PostRevaluation(Id(), Nov30));

        var sources = Sources(await LinesAsync(kernel, Receivables));

        Assert.Equal([("RV-1", null, null), ("RV-1", null, null), ("SI-1", "sales-invoice", "SI-1")], sources);
    }

    [Fact]
    public void GJU52_the_hidden_source_columns_are_part_of_the_row()
    {
        // [SCENARIO] GJU52 on the catalog: the row type carries the source (the hint is checked on the UI metadata).
        var query = JournalReads.Query(NewKernel(), JournalReads.AccountLines);
        var members = ReadMembers.Of(query.RowType).Select(m => m.Name).ToArray();

        Assert.Contains("sourceEntity", members);
        Assert.Contains("sourceId", members);
        Assert.Equal(["account"], query.Filters);
    }
}
