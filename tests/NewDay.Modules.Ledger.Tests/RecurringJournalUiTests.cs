using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Reads of docs/specs/recurring-journal-ui.md (#366) on the in-memory kernel. The new query, record and lookup do not
/// exist yet, so the tests reach them by their contract names and read rows and records as the wire shows them
/// (<see cref="KernelJson"/>, camelCase), as <see cref="JournalReads"/> does for the general journal (#363).
/// </summary>
internal static class TemplateReads
{
    public const string List = "journal.recurring-list";
    public const string Entity = "recurring-journal";

    public static QueryDefinition Query(InMemoryKernel kernel) =>
        kernel.Catalog.Queries.SingleOrDefault(q => q.Name == List)
        ?? throw new Xunit.Sdk.XunitException($"No query '{List}' is registered (spec recurring-journal-ui §1); there are {string.Join(", ", kernel.Catalog.Queries.Select(q => q.Name))}.");

    public static RecordReadDefinition Record(InMemoryKernel kernel) =>
        kernel.Catalog.RecordReads.SingleOrDefault(r => r.Entity == Entity)
        ?? throw new Xunit.Sdk.XunitException($"No record '{Entity}' is registered (spec recurring-journal-ui §2).");

    public static LookupDefinition Lookup(InMemoryKernel kernel) =>
        kernel.Catalog.Lookups.SingleOrDefault(l => l.Entity == Entity)
        ?? throw new Xunit.Sdk.XunitException($"No lookup '{Entity}' is registered (spec recurring-journal-ui §3).");

    public static QueryRequest Request(int limit = 100, string? after = null, string? q = null, string? sort = null) =>
        new(new Dictionary<string, string>(StringComparer.Ordinal), after, limit)
        {
            Search = q,
            Sort = sort is null ? null : QuerySort.Parse(sort),
        };

    /// <summary>A <c>journal.list</c> request filtered by template (spec §5), optionally by status too.</summary>
    public static QueryRequest JournalsOf(string code, int limit = 100, string? after = null, string? status = null, string? sort = null)
    {
        var filters = new Dictionary<string, string>(StringComparer.Ordinal) { ["recurringCode"] = code };
        if (status is not null)
        {
            filters["status"] = status;
        }

        return new QueryRequest(filters, after, limit) { Sort = sort is null ? null : QuerySort.Parse(sort) };
    }

    public static Task<List<JsonElement>> AllAsync(InMemoryKernel kernel, QueryRequest request, bool bounded = false, CompanyId? company = null) =>
        JournalReads.AllAsync(kernel, List, request, bounded, company);

    public static string[] Codes(IEnumerable<JsonElement> rows) => [.. rows.Select(r => JournalReads.Text(r, "code")!)];

    public static async Task<string[]> CodesAsync(InMemoryKernel kernel, QueryRequest request) => Codes(await AllAsync(kernel, request));

    public static async Task<RecordSnapshot?> SnapshotAsync(InMemoryKernel kernel, string code, CompanyId? company = null) =>
        await Record(kernel).Read(JournalReads.Scope(kernel, null, company), code, Ct);

    public static async Task<JsonElement?> RecordAsync(InMemoryKernel kernel, string code, CompanyId? company = null) =>
        await SnapshotAsync(kernel, code, company) is { } snapshot ? JournalReads.Wire(snapshot.Values) : null;

    public static async Task<JsonElement> ReadAsync(InMemoryKernel kernel, string code) =>
        await RecordAsync(kernel, code) ?? throw new Xunit.Sdk.XunitException($"recurring-journal/{code} has no record.");

    public static JsonElement[] Lines(JsonElement record) => [.. JournalReads.Member(record, "lines").EnumerateArray()];

    public static async Task<LookupOption[]> LookupAsync(InMemoryKernel kernel, string text, int limit = 20, CompanyId? company = null) =>
        [.. await Lookup(kernel).SearchAsync(JournalReads.Scope(kernel, null, company), new LookupRequest(text, limit, new Dictionary<string, string>()), Ct)];

    /// <summary>The record versions the kernel keeps of a template.</summary>
    public static long[] Versions(InMemoryKernel kernel, string code, CompanyId? company = null)
    {
        var record = LedgerStreams.RecurringJournal(company ?? Company, code);
        return [.. kernel.RecordVersions.Where(v => v.Record == record).Select(v => v.Version)];
    }

    /// <summary>
    /// A record line as <i>Edit</i> copies it (services J76, #352): only the members <c>journal.update-recurring</c>'s
    /// line takes, by name.
    /// </summary>
    public static JournalLineInput AsCommandLine(JsonElement line)
    {
        var dimensions = JournalReads.Member(line, "dimensions");
        return new JournalLineInput(
            JournalReads.Text(line, "account") ?? throw new Xunit.Sdk.XunitException($"a line without an account: {line}"),
            JournalReads.Amount(line, "amount"),
            JournalReads.Text(line, "description"),
            dimensions.ValueKind == JsonValueKind.Null
                ? null
                : [.. dimensions.EnumerateArray().Select(d => new DimensionValueRef(JournalReads.Text(d, "dimension")!, JournalReads.Text(d, "value")!))]);
    }

    /// <summary>
    /// <c>journal.update-recurring</c> with <c>ExpectedVersion</c> (spec RJ52, open question 3). The member does not exist
    /// yet, so the command is built by its constructor's parameter names; a missing member fails the test by name.
    /// </summary>
    public static Command UpdateWithVersion(string code, IReadOnlyList<JournalLineInput>? lines, long? expectedVersion, string? description = null, bool? reverseNextDay = null)
    {
        var constructor = typeof(UpdateRecurringJournal).GetConstructors().Single();
        var parameters = constructor.GetParameters();
        Assert.True(
            parameters.Any(p => p.Name == "ExpectedVersion" && p.ParameterType == typeof(long?)),
            "journal.update-recurring has no `long? ExpectedVersion` member (spec recurring-journal-ui RJ52, open question 3).");
        var values = parameters.Select(p => p.Name switch
        {
            "CommandId" => Id(),
            "Code" => code,
            "Description" => description,
            "Lines" => lines,
            "ReverseNextDay" => reverseNextDay,
            "ExpectedVersion" => expectedVersion,
            _ => p.HasDefaultValue ? p.DefaultValue : null,
        }).ToArray();
        return (Command)constructor.Invoke(values);
    }
}

/// <summary>The examples of docs/specs/recurring-journal-ui.md: six templates, created in this order.</summary>
internal static class TemplateExamples
{
    public static readonly DimensionValueRef Sales = new("DEPT", "SALES");

    public static readonly string[] CodeOrder = ["DEPR", "INS", "LOAN-INT", "PARENT", "PARKING", "RENT"];

    public static Command[] Departments() =>
    [
        new CreateDimension(Id(), "DEPT", "Department"),
        new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"),
    ];

    public static CreateRecurringJournal Parent() =>
        new(Id(), "PARENT", "Parent company recharge", [L(Expenses, 300.00m, "Management fee", Sales), L(Expenses, 200.00m, "IT services"), L(Loans, -500.00m)]);

    public static Command[] Templates() =>
    [
        RentTemplate(),
        new CreateRecurringJournal(Id(), "DEPR", "Depreciation of equipment", [L(Expenses, 120.00m), L(Loans, -120.00m)]),
        new CreateRecurringJournal(Id(), "INS", "Insurance", [L(Expenses, 80.00m), L(Loans, -80.00m)], ReverseNextDay: true),
        new CreateRecurringJournal(Id(), "LOAN-INT", "Loan interest accrual", [L(Expenses, 25.50m), L(Loans, -25.50m)], ReverseNextDay: true),
        Parent(),
        new CreateRecurringJournal(Id(), "PARKING", "Parking spaces", [L(Expenses, 60.00m), L(Bank, -60.00m)]),
    ];

    public static InMemoryKernel Kernel(params Command[] more) => NewKernel([.. Departments(), .. Templates(), .. more]);

    public static CommandContext OtherCompany() =>
        TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };

    /// <summary>Runs commands in another company of the tenant (its own pack), failing unless each commits.</summary>
    public static CommandContext InOtherCompany(InMemoryKernel kernel, params Command[] commands)
    {
        var other = OtherCompany();
        foreach (var command in new Command[]
        {
            new CreateCompany(Id(), other.Company.Value, "Teine OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
        }.Concat(commands))
        {
            var result = kernel.Execute(other, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        return other;
    }
}

/// <summary>docs/specs/recurring-journal-ui.md §1: the list of templates (<c>journal.recurring-list</c>).</summary>
public sealed class RecurringJournalListTests
{
    [Fact]
    public void RJ1_the_list_is_a_query_of_recurring_journal_rows_searchable_by_code_and_description_sorted_by_code()
    {
        // [SCENARIO] RJ1 on the catalog: what the screen may ask for (list-usability §1).
        var query = TemplateReads.Query(NewKernel());

        Assert.Equal(TemplateReads.Entity, query.Entity);
        Assert.Equal(["code", "description"], query.Searchable);
        Assert.Equal(["code"], query.Sortable);
        Assert.Equal(new QuerySort("code", false), query.DefaultSort);
        Assert.Empty(query.Filters);
        Assert.Empty(query.Ranges);
        Assert.Equal(
            ["id", "code", "description", "total", "reverseNextDay"],
            ReadMembers.Of(query.RowType).Select(m => m.Name).ToArray());
    }

    [Fact]
    public async Task RJ2_the_templates_come_in_code_order_with_description_total_of_the_debits_and_the_reversal_flag()
    {
        // [SCENARIO] RJ2: PARENT's total is its two debits (300.00 + 200.00), not the sum of all amounts' sizes.
        var kernel = TemplateExamples.Kernel();

        var rows = await TemplateReads.AllAsync(kernel, TemplateReads.Request());

        Assert.Equal(TemplateExamples.CodeOrder, TemplateReads.Codes(rows));
        var rent = rows.Single(r => JournalReads.Text(r, "code") == "RENT");
        Assert.Equal("RENT", JournalReads.Text(rent, "id"));
        Assert.Equal("Office rent", JournalReads.Text(rent, "description"));
        Assert.Equal(500.00m, JournalReads.Amount(rent, "total"));
        Assert.False(JournalReads.Member(rent, "reverseNextDay").GetBoolean());

        Assert.True(JournalReads.Member(rows.Single(r => JournalReads.Text(r, "code") == "INS"), "reverseNextDay").GetBoolean());
        Assert.Equal(25.50m, JournalReads.Amount(rows.Single(r => JournalReads.Text(r, "code") == "LOAN-INT"), "total"));
        Assert.Equal(500.00m, JournalReads.Amount(rows.Single(r => JournalReads.Text(r, "code") == "PARENT"), "total"));
        Assert.Equal(60.00m, JournalReads.Amount(rows.Single(r => JournalReads.Text(r, "code") == "PARKING"), "total"));
    }

    [Theory]
    [InlineData("rent", new[] { "RENT" })]
    [InlineData("RENT", new[] { "RENT" })]
    [InlineData("par", new[] { "PARENT", "PARKING" })]
    [InlineData("accrual", new[] { "LOAN-INT" })]
    [InlineData("office", new[] { "RENT" })]
    [InlineData("ent", new string[0])]
    [InlineData("fee", new string[0])]
    public async Task RJ3_search_matches_word_starts_of_the_code_and_the_template_description_not_the_line_texts(string q, string[] expected)
    {
        // [SCENARIO] RJ3: "Parent" is not found by "rent" (no word start); "Management fee" is a line's text.
        var kernel = TemplateExamples.Kernel();

        Assert.Equal(expected, await TemplateReads.CodesAsync(kernel, TemplateReads.Request(q: q)));
    }

    [Fact]
    public async Task RJ4_sort_by_code_and_its_exact_reverse()
    {
        // [SCENARIO] RJ4
        var kernel = TemplateExamples.Kernel();

        Assert.Equal(TemplateExamples.CodeOrder, await TemplateReads.CodesAsync(kernel, TemplateReads.Request(sort: "code")));
        Assert.Equal(TemplateExamples.CodeOrder.Reverse().ToArray(), await TemplateReads.CodesAsync(kernel, TemplateReads.Request(sort: "-code")));
    }

    [Fact]
    public async Task RJ5_a_changed_template_is_listed_once_with_its_new_description_and_total_in_the_same_commit()
    {
        // [SCENARIO] RJ5: read your writes; the index entry moves, it is not added twice.
        var kernel = TemplateExamples.Kernel();
        _ = Run(kernel, new UpdateRecurringJournal(Id(), "RENT", "Office and parking rent", [L(Expenses, 550.00m), L(Bank, -550.00m)]));

        var found = await TemplateReads.AllAsync(kernel, TemplateReads.Request(q: "parking"));
        var all = await TemplateReads.AllAsync(kernel, TemplateReads.Request());

        Assert.Equal(["PARKING", "RENT"], TemplateReads.Codes(found));
        var rent = Assert.Single(all, r => JournalReads.Text(r, "code") == "RENT");
        Assert.Equal("Office and parking rent", JournalReads.Text(rent, "description"));
        Assert.Equal(550.00m, JournalReads.Amount(rent, "total"));
        Assert.Equal(6, all.Count);
    }

    [Fact]
    public async Task RJ6_230_templates_page_100_100_30_each_once_in_code_order_and_each_page_reads_O_page()
    {
        // [SCENARIO] RJ6: a list index over the record category, not the category read whole (paged-read-models L2, L10).
        var codes = Enumerable.Range(1, 230).Select(i => $"T{i:D3}").ToArray();
        var shuffled = codes.OrderBy(c => (int.Parse(c[1..], CultureInfo.InvariantCulture) * 7919) % 230).ToArray();
        var kernel = NewKernel([.. shuffled.Select(c => (Command)new CreateRecurringJournal(Id(), c, $"Template {c}", [L(Expenses, 1.00m), L(Loans, -1.00m)]))]);

        var store = new CountingStateStore(kernel);
        var sizes = new List<int>();
        var rows = new List<JsonElement>();
        string? after = null;
        do
        {
            store.Reset();
            var page = await TemplateReads.Query(kernel).Read(JournalReads.Scope(kernel, store), TemplateReads.Request(limit: 100, after: after), Ct);
            Assert.True(store.StatesRead <= JournalReads.Bound(100), $"a page of 100 read {store.StatesRead} states.");
            sizes.Add(page.Rows.Count);
            rows.AddRange(page.Rows.Select(JournalReads.Wire));
            after = page.Next;
        }
        while (after is not null && sizes.Count < 10);

        Assert.Equal([100, 100, 30], sizes);
        Assert.Equal(codes, TemplateReads.Codes(rows));
    }

    [Fact]
    public async Task RJ7_each_company_sees_only_its_own_templates()
    {
        // [SCENARIO] RJ7
        var kernel = NewKernel(RentTemplate());
        var other = TemplateExamples.InOtherCompany(
            kernel,
            new CreateRecurringJournal(Id(), "RENT", "Garage rent", [L(Expenses, 90.00m), L(Bank, -90.00m)]),
            new CreateRecurringJournal(Id(), "DEPR", "Depreciation of equipment", [L(Expenses, 120.00m), L(Loans, -120.00m)]));

        var ours = await TemplateReads.AllAsync(kernel, TemplateReads.Request());
        var theirs = await TemplateReads.AllAsync(kernel, TemplateReads.Request(), company: other.Company);

        Assert.Equal([("RENT", "Office rent")], ours.Select(r => (JournalReads.Text(r, "code")!, JournalReads.Text(r, "description")!)).ToArray());
        Assert.Equal([("DEPR", "Depreciation of equipment"), ("RENT", "Garage rent")], theirs.Select(r => (JournalReads.Text(r, "code")!, JournalReads.Text(r, "description")!)).ToArray());
    }

    [Fact]
    public async Task RJ8_a_simulated_template_is_never_listed()
    {
        // [SCENARIO] RJ8: simulate writes no index entry (paged-read-models L2).
        var kernel = TemplateExamples.Kernel();
        var before = JsonSerializer.Serialize(await TemplateReads.AllAsync(kernel, TemplateReads.Request()));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new CreateRecurringJournal(Id(), "WATER", "Water", [L(Expenses, 10.00m), L(Bank, -10.00m)])));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));

        Assert.Equal(before, JsonSerializer.Serialize(await TemplateReads.AllAsync(kernel, TemplateReads.Request())));
        Assert.DoesNotContain("WATER", await TemplateReads.CodesAsync(kernel, TemplateReads.Request()));
        Assert.Equal(TemplateExamples.CodeOrder, await TemplateReads.CodesAsync(kernel, TemplateReads.Request()));
    }
}

/// <summary>docs/specs/recurring-journal-ui.md §2: the template record (<c>recurring-journal</c>).</summary>
public sealed class RecurringJournalRecordTests
{
    private static string NameOf(InMemoryKernel kernel, string account) =>
        kernel.State<AccountState>(FinanceStreams.Account(Company, account))?.Name ?? throw new InvalidOperationException($"No account {account}.");

    [Fact]
    public void RJ20_the_record_line_carries_display_members_and_the_commands_members_with_amount_and_dimensions_hidden()
    {
        // [SCENARIO] RJ20 on the catalog: the line shows Debit and Credit, and keeps the signed amount and the dimension
        // list under the command's names for Edit, hidden (open question 6).
        var record = TemplateReads.Record(NewKernel());
        var lineType = ReadMembers.Of(record.ViewType).Single(m => m.Name == "lines").Property.PropertyType.GetGenericArguments().Single();
        var members = ReadMembers.Of(lineType).ToDictionary(m => m.Name, StringComparer.Ordinal);

        Assert.Equal(
            ["lineNo", "account", "accountName", "description", "debit", "credit", "amount", "dimensions", "dimensionValues"],
            members.Keys.ToArray());
        Assert.True(members["lineNo"].Has<HiddenAttribute>());
        Assert.True(members["amount"].Has<HiddenAttribute>(), "the signed amount is for Edit; the record shows Debit and Credit.");
        Assert.True(members["dimensions"].Has<HiddenAttribute>(), "the dimension list is for Edit; the record shows dimensionValues.");
        Assert.False(members["debit"].Has<HiddenAttribute>());
        Assert.False(members["dimensionValues"].Has<HiddenAttribute>());
        Assert.Equal("account", members["account"].Get<ReferenceAttribute>()?.Entity);
    }

    [Fact]
    public async Task RJ20_the_record_shows_the_template_and_its_lines_with_debit_credit_and_the_commands_members()
    {
        // [SCENARIO] RJ20
        var kernel = TemplateExamples.Kernel();

        var snapshot = await TemplateReads.SnapshotAsync(kernel, "RENT");
        Assert.NotNull(snapshot);
        Assert.Equal(LedgerStreams.RecurringJournal(Company, "RENT"), snapshot.Stream);
        Assert.Equal(1, snapshot.Version);
        var record = JournalReads.Wire(snapshot.Values);

        Assert.Equal("RENT", JournalReads.Text(record, "code"));
        Assert.Equal("Office rent", JournalReads.Text(record, "description"));
        Assert.False(JournalReads.Member(record, "reverseNextDay").GetBoolean());
        Assert.Equal(500.00m, JournalReads.Amount(record, "total"));

        var lines = TemplateReads.Lines(record);
        Assert.Equal(2, lines.Length);
        Assert.Equal(1, JournalReads.Member(lines[0], "lineNo").GetInt32());
        Assert.Equal(("4100", NameOf(kernel, Expenses)), (JournalReads.Text(lines[0], "account"), JournalReads.Text(lines[0], "accountName")));
        Assert.True(JournalReads.IsNull(lines[0], "description"), "a line without its own text shows none: never the template's description (open question 12).");
        Assert.Equal((500.00m, 0m, 500.00m), (JournalReads.Amount(lines[0], "debit"), JournalReads.Amount(lines[0], "credit"), JournalReads.Amount(lines[0], "amount")));
        Assert.True(JournalReads.IsNull(lines[0], "dimensions"));
        Assert.True(JournalReads.IsNull(lines[0], "dimensionValues"));

        Assert.Equal(2, JournalReads.Member(lines[1], "lineNo").GetInt32());
        Assert.Equal(("1020", NameOf(kernel, Bank)), (JournalReads.Text(lines[1], "account"), JournalReads.Text(lines[1], "accountName")));
        Assert.True(JournalReads.IsNull(lines[1], "description"));
        Assert.Equal((0m, 500.00m, -500.00m), (JournalReads.Amount(lines[1], "debit"), JournalReads.Amount(lines[1], "credit"), JournalReads.Amount(lines[1], "amount")));
    }

    [Fact]
    public async Task RJ21_lines_keep_their_own_texts_and_their_dimensions_as_the_command_takes_them_and_as_text()
    {
        // [SCENARIO] RJ21
        var kernel = TemplateExamples.Kernel();

        var record = await TemplateReads.ReadAsync(kernel, "PARENT");
        var lines = TemplateReads.Lines(record);

        Assert.Equal(500.00m, JournalReads.Amount(record, "total"));
        Assert.Equal(3, lines.Length);
        Assert.Equal(("Management fee", 300.00m, 300.00m), (JournalReads.Text(lines[0], "description"), JournalReads.Amount(lines[0], "debit"), JournalReads.Amount(lines[0], "amount")));
        var dimension = Assert.Single(JournalReads.Member(lines[0], "dimensions").EnumerateArray());
        Assert.Equal(("DEPT", "SALES"), (JournalReads.Text(dimension, "dimension"), JournalReads.Text(dimension, "value")));
        Assert.Equal("DEPT=SALES", JournalReads.Text(lines[0], "dimensionValues"));

        Assert.Equal(("IT services", 200.00m), (JournalReads.Text(lines[1], "description"), JournalReads.Amount(lines[1], "debit")));
        Assert.True(JournalReads.IsNull(lines[1], "dimensions"));
        Assert.True(JournalReads.IsNull(lines[1], "dimensionValues"));

        Assert.Equal("2000", JournalReads.Text(lines[2], "account"));
        Assert.True(JournalReads.IsNull(lines[2], "description"));
        Assert.Equal((0m, 500.00m, -500.00m), (JournalReads.Amount(lines[2], "debit"), JournalReads.Amount(lines[2], "credit"), JournalReads.Amount(lines[2], "amount")));
    }

    [Fact]
    public async Task RJ21_two_dimensions_on_a_line_are_kept_in_the_order_given_in_both_shapes()
    {
        var kernel = NewKernel(
        [
            .. TemplateExamples.Departments(),
            new CreateDimension(Id(), "PROJECT", "Project"),
            new CreateDimensionValue(Id(), "PROJECT", "WEB", "Web shop"),
            new CreateRecurringJournal(Id(), "SPLIT", "Split", [L(Expenses, 10.00m, null, TemplateExamples.Sales, new DimensionValueRef("PROJECT", "WEB")), L(Loans, -10.00m)]),
        ]);

        var line = TemplateReads.Lines(await TemplateReads.ReadAsync(kernel, "SPLIT"))[0];

        Assert.Equal("DEPT=SALES, PROJECT=WEB", JournalReads.Text(line, "dimensionValues"));
        Assert.Equal(
            [("DEPT", "SALES"), ("PROJECT", "WEB")],
            JournalReads.Member(line, "dimensions").EnumerateArray().Select(d => (JournalReads.Text(d, "dimension")!, JournalReads.Text(d, "value")!)).ToArray());
    }

    [Fact]
    public async Task RJ22_a_changed_template_reads_as_version_2_with_its_new_lines_and_total()
    {
        // [SCENARIO] RJ22 (month-end G22)
        var kernel = TemplateExamples.Kernel();
        _ = Run(kernel, new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 550.00m), L(Bank, -550.00m)]));

        var snapshot = await TemplateReads.SnapshotAsync(kernel, "RENT");
        Assert.NotNull(snapshot);
        var record = JournalReads.Wire(snapshot.Values);

        Assert.Equal(2, snapshot.Version);
        Assert.Equal([1L, 2L], TemplateReads.Versions(kernel, "RENT"));
        Assert.Equal("Office rent", JournalReads.Text(record, "description"));
        Assert.Equal(550.00m, JournalReads.Amount(record, "total"));
        Assert.Equal([550.00m, -550.00m], TemplateReads.Lines(record).Select(l => JournalReads.Amount(l, "amount")).ToArray());
    }

    [Fact]
    public async Task RJ23_a_template_line_shows_the_accounts_name_as_it_is_today()
    {
        // [SCENARIO] RJ23: the template is not posted (contrast GJU24, open question 5).
        var kernel = TemplateExamples.Kernel();
        _ = Run(kernel, new UpdateAccount(Id(), Expenses, Name: "Renamed operating expenses"));

        var line = TemplateReads.Lines(await TemplateReads.ReadAsync(kernel, "RENT"))[0];

        Assert.Equal("Renamed operating expenses", JournalReads.Text(line, "accountName"));
    }

    [Fact]
    public async Task RJ24_an_unknown_code_or_another_companys_template_has_no_record()
    {
        // [SCENARIO] RJ24
        var kernel = NewKernel();
        var other = TemplateExamples.InOtherCompany(kernel, new CreateRecurringJournal(Id(), "DEPR", "Depreciation", [L(Expenses, 1.00m), L(Loans, -1.00m)]));

        Assert.NotNull(await TemplateReads.RecordAsync(kernel, "DEPR", other.Company));
        Assert.Null(await TemplateReads.RecordAsync(kernel, "DEPR"));
        Assert.Null(await TemplateReads.RecordAsync(kernel, "WATER"));
    }

    [Fact]
    public void RJ25_the_record_is_titled_by_its_code_has_history_posted_journals_and_Post_now_and_Edit()
    {
        // [SCENARIO] RJ25
        var record = TemplateReads.Record(NewKernel());

        Assert.Equal(LedgerStreams.RecurringJournalCategory, record.Category);
        Assert.Equal("code", record.TitleField);
        Assert.Null(record.NumberField);
        Assert.Null(record.StatusField);
        Assert.False(record.Journal, "a template posts nothing, so it has no entries section.");
        Assert.True(record.History);
        Assert.Null(record.Restore);

        var postings = Assert.Single(record.Related);
        Assert.Equal(("postings", "journal.list", "recurringCode"), (postings.Id, postings.Query, postings.Filter));
        Assert.Equal(("Posted journals", "Kirjendatud kanded"), (postings.Labels["en"], postings.Labels["et"]));
        Assert.Equal(["number", "postingDate", "status", "total", "reversedOn"], postings.Columns);

        Assert.Equal(["journal.post-recurring", "journal.update-recurring"], record.Actions.Select(a => a.Command).ToArray());
        var post = record.Actions[0];
        Assert.Equal(
            new Dictionary<string, string> { ["code"] = "$self", ["postingDate"] = "$today" },
            post.Prefill.ToDictionary(p => p.Key, p => p.Value));
        Assert.NotNull(post.Labels);
        Assert.Equal(("Post now", "Kirjenda kohe"), (post.Labels["en"], post.Labels["et"]));
        Assert.Null(post.WhenField);
        Assert.Null(post.UnlessField);

        var edit = record.Actions[1];
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["code"] = "$self",
                ["description"] = "description",
                ["lines"] = "lines",
                ["reverseNextDay"] = "reverseNextDay",
                ["expectedVersion"] = "$version",
            },
            edit.Prefill.ToDictionary(p => p.Key, p => p.Value));
        Assert.NotNull(edit.Labels);
        Assert.Equal(("Edit", "Muuda"), (edit.Labels["en"], edit.Labels["et"]));
        Assert.Null(edit.WhenField);
    }

    [Fact]
    public void RJ25_every_prefilled_record_field_exists_on_the_record_and_every_line_member_the_command_takes_is_a_record_line_member()
    {
        // #352: Edit copies by name, so the record must carry each member the command's line takes, under that name.
        var record = TemplateReads.Record(NewKernel());
        var fields = ReadMembers.Of(record.ViewType).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var edit = record.Actions.Single(a => a.Command == "journal.update-recurring");

        foreach (var source in edit.Prefill.Values.Where(v => !v.StartsWith('$')))
        {
            Assert.Contains(source, fields);
        }

        var linesMember = ReadMembers.Of(record.ViewType).Single(m => m.Name == "lines");
        var lineType = linesMember.Property.PropertyType.GetGenericArguments().Single();
        var lineMembers = ReadMembers.Of(lineType).Select(m => m.Name).ToArray();
        foreach (var commandMember in new[] { "account", "amount", "description", "dimensions" })
        {
            Assert.Contains(commandMember, lineMembers);
        }
    }
}

/// <summary>docs/specs/recurring-journal-ui.md §3: the lookup <c>recurring-journal</c>.</summary>
public sealed class RecurringJournalLookupTests
{
    [Fact]
    public async Task RJ30_the_lookup_offers_templates_by_code_and_description_in_code_order_up_to_the_limit()
    {
        // [SCENARIO] RJ30
        var kernel = TemplateExamples.Kernel();

        var all = await TemplateReads.LookupAsync(kernel, "");

        Assert.Equal(TemplateExamples.CodeOrder, all.Select(o => o.Id).ToArray());
        Assert.Equal(new LookupOption("RENT", "RENT", "Office rent"), all.Single(o => o.Id == "RENT"));
        Assert.Equal(["PARENT", "PARKING"], (await TemplateReads.LookupAsync(kernel, "par")).Select(o => o.Id).ToArray());
        Assert.Equal(["LOAN-INT"], (await TemplateReads.LookupAsync(kernel, "accrual")).Select(o => o.Id).ToArray());
        Assert.Equal(["DEPR", "INS"], (await TemplateReads.LookupAsync(kernel, "", limit: 2)).Select(o => o.Id).ToArray());
    }

    [Fact]
    public async Task RJ31_the_lookup_offers_only_the_companys_own_templates()
    {
        // [SCENARIO] RJ31
        var kernel = NewKernel(RentTemplate());
        _ = TemplateExamples.InOtherCompany(kernel, new CreateRecurringJournal(Id(), "RENT", "Garage rent", [L(Expenses, 90.00m), L(Bank, -90.00m)]));

        var options = await TemplateReads.LookupAsync(kernel, "rent");

        Assert.Equal([new LookupOption("RENT", "RENT", "Office rent")], options);
    }

    [Fact]
    public async Task RJ30_a_lookup_page_reads_O_limit_however_many_templates_there_are()
    {
        var kernel = NewKernel([.. Enumerable.Range(1, 150).Select(i => (Command)new CreateRecurringJournal(Id(), $"T{i:D3}", $"Template {i}", [L(Expenses, 1.00m), L(Loans, -1.00m)]))]);
        var store = new CountingStateStore(kernel);

        var options = await TemplateReads.Lookup(kernel).SearchAsync(JournalReads.Scope(kernel, store), new LookupRequest("", 20, new Dictionary<string, string>()), Ct);

        Assert.Equal(20, options.Count);
        Assert.Equal("T001", options[0].Id);
        Assert.True(store.StatesRead <= JournalReads.Bound(20), $"a lookup of 20 read {store.StatesRead} states.");
    }
}

/// <summary>docs/specs/recurring-journal-ui.md §4: <i>Edit</i> round trip and the expected version.</summary>
public sealed class RecurringJournalEditTests
{
    private static async Task<UpdateRecurringJournal> UnchangedEditAsync(InMemoryKernel kernel, string code, Func<decimal, decimal>? rescale = null)
    {
        var record = await TemplateReads.ReadAsync(kernel, code);
        var lines = TemplateReads.Lines(record)
            .Select(TemplateReads.AsCommandLine)
            .Select(l => rescale is null ? l : l with { Amount = rescale(l.Amount) })
            .ToArray();
        return new UpdateRecurringJournal(
            Id(),
            JournalReads.Text(record, "code")!,
            JournalReads.Text(record, "description"),
            lines,
            JournalReads.Member(record, "reverseNextDay").GetBoolean());
    }

    [Theory]
    [InlineData("RENT")]
    [InlineData("PARENT")]
    [InlineData("INS")]
    public async Task RJ51_the_record_copied_by_name_is_exactly_the_template_so_an_unchanged_Edit_saves_nothing(string code)
    {
        // [SCENARIO] RJ51 (J78): PARENT has a dimension and a line without a description; INS reverses next day.
        var kernel = TemplateExamples.Kernel();
        var state = kernel.State<RecurringJournalState>(LedgerStreams.RecurringJournal(Company, code));
        Assert.NotNull(state);
        var edit = await UnchangedEditAsync(kernel, code);

        Assert.Equal(Json(state.Lines), Json(edit.Lines));
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(edit));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(edit));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.True(executed.Committed && executed.Succeeded, Json(executed.Errors));
        Assert.Empty(executed.Events);
        Assert.Empty(executed.Steps.SelectMany(s => s.Records));
        Assert.Empty(simulated.Steps.SelectMany(s => s.Records));
        Assert.Equal([1L], TemplateReads.Versions(kernel, code));
    }

    [Fact]
    public async Task RJ51_amounts_written_at_another_scale_are_the_same_amounts_and_save_nothing()
    {
        // [SCENARIO] RJ51: the web sends "500" for 500.00.
        var kernel = TemplateExamples.Kernel();
        var edit = await UnchangedEditAsync(kernel, "RENT", a => decimal.Parse(a.ToString("0.############", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));

        Assert.Equal("500", edit.Lines![0].Amount.ToString(CultureInfo.InvariantCulture));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(edit));

        Assert.True(executed.Committed && executed.Succeeded, Json(executed.Errors));
        Assert.Empty(executed.Steps.SelectMany(s => s.Records));
        Assert.Equal([1L], TemplateReads.Versions(kernel, "RENT"));
    }

    [Fact]
    public async Task RJ53_changing_two_amounts_on_Edit_keeps_the_other_line_its_dimension_and_its_text()
    {
        // [SCENARIO] RJ53
        var kernel = TemplateExamples.Kernel();
        var record = await TemplateReads.ReadAsync(kernel, "PARENT");
        var lines = TemplateReads.Lines(record).Select(TemplateReads.AsCommandLine).ToArray();
        lines[1] = lines[1] with { Amount = 250.00m };
        lines[2] = lines[2] with { Amount = -550.00m };

        _ = Run(kernel, new UpdateRecurringJournal(Id(), "PARENT", JournalReads.Text(record, "description"), lines, false));

        var state = kernel.State<RecurringJournalState>(LedgerStreams.RecurringJournal(Company, "PARENT"));
        Assert.NotNull(state);
        Assert.Equal([1L, 2L], TemplateReads.Versions(kernel, "PARENT"));
        Assert.Equal("Parent company recharge", state.Description);
        Assert.False(state.ReverseNextDay);
        Assert.Equal(
            Json(new[] { L(Expenses, 300.00m, "Management fee", TemplateExamples.Sales), L(Expenses, 250.00m, "IT services"), L(Loans, -550.00m) }),
            Json(state.Lines));
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(3L)]
    [InlineData(5L)]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void RJ52_an_Edit_of_any_version_but_the_current_one_is_refused_naming_the_current_version_and_saves_nothing(long expected)
    {
        // [SCENARIO] RJ52: RENT is at version 2. An older version (another person saved meanwhile), a version that never
        // existed (3, 5) and a version that cannot exist (0, -1) are all refused with the version RENT is really at.
        var kernel = TemplateExamples.Kernel(new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 550.00m), L(Bank, -550.00m)]));
        var stale = TemplateReads.UpdateWithVersion("RENT", [L(Expenses, 600.00m), L(Bank, -600.00m)], expectedVersion: expected);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(stale));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(stale));

        var error = Assert.Single(executed.Errors);
        Assert.Equal(("journal.recurring-version-conflict", "expectedVersion", "version-current"), (error.Code, error.Field, error.Rule));
        Assert.NotNull(error.Args);
        Assert.Equal("RENT", error.Args["code"]);
        Assert.Equal("2", error.Args["version"]);
        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.False(executed.Committed);
        Assert.Equal([1L, 2L], TemplateReads.Versions(kernel, "RENT"));
        Assert.Equal(550.00m, kernel.State<RecurringJournalState>(LedgerStreams.RecurringJournal(Company, "RENT"))!.Lines[0].Amount);
    }

    [Fact]
    public void RJ52_after_several_changes_the_refusal_names_the_latest_version()
    {
        // The current version is the record's latest, not its first or a count of something else.
        var kernel = TemplateExamples.Kernel(
            new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 550.00m), L(Bank, -550.00m)]),
            new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 560.00m), L(Bank, -560.00m)]),
            new UpdateRecurringJournal(Id(), "RENT", Description: "Office rent 2027"));

        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(TemplateReads.UpdateWithVersion("RENT", [L(Expenses, 600.00m), L(Bank, -600.00m)], expectedVersion: 2)));

        var error = Assert.Single(executed.Errors);
        Assert.Equal("journal.recurring-version-conflict", error.Code);
        Assert.Equal("4", error.Args?["version"]);
        Assert.Equal([1L, 2L, 3L, 4L], TemplateReads.Versions(kernel, "RENT"));
    }

    [Fact]
    public void RJ52_an_Edit_of_the_current_version_saves_and_one_without_a_version_saves_unchecked()
    {
        // [SCENARIO] RJ52
        var kernel = TemplateExamples.Kernel(new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 550.00m), L(Bank, -550.00m)]));

        _ = Run(kernel, TemplateReads.UpdateWithVersion("RENT", [L(Expenses, 600.00m), L(Bank, -600.00m)], expectedVersion: 2));
        _ = Run(kernel, TemplateReads.UpdateWithVersion("RENT", [L(Expenses, 650.00m), L(Bank, -650.00m)], expectedVersion: null));

        Assert.Equal([1L, 2L, 3L, 4L], TemplateReads.Versions(kernel, "RENT"));
        Assert.Equal(650.00m, kernel.State<RecurringJournalState>(LedgerStreams.RecurringJournal(Company, "RENT"))!.Lines[0].Amount);
    }
}

/// <summary>docs/specs/recurring-journal-ui.md §2 and §5: a template's posted journals through <c>journal.list</c>.</summary>
public sealed class RecurringJournalPostingsTests
{
    private static InMemoryKernel Rj26() =>
        NewKernel(
            RentTemplate(),
            RentTemplate(code: "RENT-2"),
            new CreateRecurringJournal(Id(), "PARKING", "Parking spaces", [L(Expenses, 60.00m), L(Bank, -60.00m)]),
            new CreateRecurringJournal(Id(), "DEPR", "Depreciation of equipment", [L(Expenses, 120.00m), L(Loans, -120.00m)]),
            PostRent(Oct(31)),                                                                       // GJ-1
            Journal(Expenses, Loans, 40.00m, Nov(15), "Office rent correction"),                      // GJ-2
            PostRent(Nov30),                                                                          // GJ-3
            new PostRecurringJournal(Id(), "PARKING", Nov30),                                         // GJ-4
            PostRent(Dec1, code: "RENT-2"),                                                           // GJ-5
            new ReverseJournal(Id(), "GJ-1", Oct(31)));

    private static async Task<string[]> NumbersAsync(InMemoryKernel kernel, QueryRequest request) =>
        JournalReads.Numbers(await JournalReads.AllAsync(kernel, JournalReads.List, request));

    [Fact]
    public void RJ26_journal_list_takes_a_recurringCode_filter()
    {
        // Amends GJU1: the query's filters are status and recurringCode (open question 4).
        var query = JournalReads.Query(NewKernel(), JournalReads.List);

        Assert.Equal(["status", "recurringCode"], query.Filters);
    }

    [Fact]
    public async Task RJ26_the_journals_of_a_template_are_exactly_those_posted_from_it_newest_first()
    {
        // [SCENARIO] RJ26: GJ-2 mentions rent but has no template; RENT-2 is another template (partitions never mix).
        var kernel = Rj26();

        Assert.Equal(["GJ-3", "GJ-1"], await NumbersAsync(kernel, TemplateReads.JournalsOf("RENT")));
        Assert.Equal(["GJ-1"], await NumbersAsync(kernel, TemplateReads.JournalsOf("RENT", status: "reversed")));
        Assert.Equal(["GJ-3"], await NumbersAsync(kernel, TemplateReads.JournalsOf("RENT", status: "posted")));
        Assert.Equal(["GJ-4"], await NumbersAsync(kernel, TemplateReads.JournalsOf("PARKING")));
        Assert.Equal(["GJ-5"], await NumbersAsync(kernel, TemplateReads.JournalsOf("RENT-2")));
        Assert.Empty(await NumbersAsync(kernel, TemplateReads.JournalsOf("DEPR")));
        Assert.Equal(["GJ-5", "GJ-4", "GJ-3", "GJ-2", "GJ-1"], await NumbersAsync(kernel, JournalReads.Request()));
    }

    [Theory]
    [InlineData("rent")]
    [InlineData("Rent")]
    [InlineData("RENT")]
    public async Task RJ26_the_template_filter_matches_the_code_whatever_its_case_alone_with_a_status_and_with_a_sort(string code)
    {
        // [SCENARIO] RJ26 (review of #366): as other list filters (ListKeys.Id), case does not matter, whichever path serves
        // the read: the template's partition alone, or the row check that runs with a second condition or another order.
        var kernel = Rj26();

        Assert.Equal(["GJ-3", "GJ-1"], await NumbersAsync(kernel, TemplateReads.JournalsOf(code)));
        Assert.Equal(["GJ-3"], await NumbersAsync(kernel, TemplateReads.JournalsOf(code, status: "posted")));
        Assert.Equal(["GJ-1"], await NumbersAsync(kernel, TemplateReads.JournalsOf(code, status: "reversed")));
        Assert.Equal(["GJ-1", "GJ-3"], await NumbersAsync(kernel, TemplateReads.JournalsOf(code, sort: "number")));
        Assert.Equal(["GJ-3", "GJ-1"], await NumbersAsync(kernel, TemplateReads.JournalsOf(code, sort: "-number")));
        Assert.Equal(["GJ-1", "GJ-3"], await NumbersAsync(kernel, TemplateReads.JournalsOf(code, sort: "postingDate")));
    }

    [Fact]
    public async Task RJ26_a_lower_case_code_never_mixes_templates_that_differ_only_after_a_prefix()
    {
        var kernel = Rj26();

        Assert.Equal(["GJ-5"], await NumbersAsync(kernel, TemplateReads.JournalsOf("rent-2")));
        Assert.Equal(["GJ-5"], await NumbersAsync(kernel, TemplateReads.JournalsOf("rent-2", status: "posted", sort: "number")));
    }

    [Fact]
    public async Task RJ27_a_templates_journals_page_O_page_among_many_other_journals()
    {
        // [SCENARIO] RJ27: a partition of the journal list index per template, not a scan of every journal.
        var start = new DateOnly(2026, 1, 1);
        var dates = Enumerable.Range(0, 120).Select(i => start.AddDays(i * 3)).ToArray();
        var kernel = NewKernel(
        [
            RentTemplate(),
            .. dates.SelectMany(d => new Command[] { PostRent(d), Journal(Expenses, Loans, 1.00m, d, "Other journal") }),
        ]);
        var expected = kernel.Log.Select(e => e.Event).OfType<JournalPosted>()
            .Where(p => p.RecurringCode == "RENT")
            .OrderByDescending(p => p.PostingDate).ThenByDescending(p => JournalReads.NumberOf(p.No))
            .Select(p => p.No)
            .ToArray();
        Assert.Equal(120, expected.Length);

        var store = new CountingStateStore(kernel);
        var sizes = new List<int>();
        var numbers = new List<string>();
        string? after = null;
        do
        {
            store.Reset();
            var page = await JournalReads.PageAsync(kernel, JournalReads.List, TemplateReads.JournalsOf("RENT", limit: 50, after: after), store);
            Assert.True(store.StatesRead <= JournalReads.Bound(50), $"a page of 50 read {store.StatesRead} states.");
            sizes.Add(page.Rows.Count);
            numbers.AddRange(page.Rows.Select(JournalReads.Wire).Select(r => JournalReads.Text(r, "number")!));
            after = page.Next;
        }
        while (after is not null && sizes.Count < 10);

        Assert.Equal([50, 50, 20], sizes);
        Assert.Equal(expected, numbers);
    }
}
