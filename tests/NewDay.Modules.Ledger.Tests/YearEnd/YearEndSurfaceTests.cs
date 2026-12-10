using System.Globalization;
using System.Reflection;
using System.Text.Json;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/year-end-close.md §9 (increment B), in process: the labels table, the errors' en and et texts and next steps
/// (#272), the scopes (decision 15), and the fiscal year list and record (grid <c>fiscal-year.list</c>, record
/// <c>fiscal-year</c>) read as the wire shows them. The generated contracts (UI metadata, MCP, OpenAPI) are checked in
/// <c>NewDay.Contracts.Tests</c> and the web; REST and MCP refusals in <c>NewDay.Host.Tests</c>.
/// </summary>
public sealed class YearEndSurfaceTests
{
    private static readonly string[] Languages = ["en", "et"];

    private const string FiscalYearList = "fiscal-year.list";
    private const string FiscalYearEntity = "fiscal-year";

    // ---- labels ---------------------------------------------------------------------------------------------------

    public static TheoryData<Type, string, string, string> Labels() => new()
    {
        { typeof(CloseFiscalYear), "year-end.close", "Close fiscal year", "Sulge majandusaasta" },
        { typeof(ReopenFiscalYear), "year-end.reopen", "Reopen fiscal year", "Ava majandusaasta uuesti" },
        { typeof(HardCloseFiscalYear), "year-end.hard-close", "Hard-close fiscal year", "Lukusta majandusaasta" },
        { typeof(YearClosed), "year-end.closed", "Fiscal year closed", "Majandusaasta suletud" },
        { typeof(YearReopened), "year-end.reopened", "Fiscal year reopened", "Majandusaasta uuesti avatud" },
        { typeof(YearClosingReversed), "year-end.closing-reversed", "Closing entry reversed", "Sulgemiskanne tühistatud" },
        { typeof(YearHardClosed), "year-end.hard-closed", "Fiscal year hard-closed", "Majandusaasta lõplikult suletud" },
    };

    [Theory]
    [MemberData(nameof(Labels))]
    public void Labels_table_each_command_and_event_has_its_contract_name_and_en_and_et_label(Type type, string contract, string en, string et)
    {
        Assert.Equal(contract, ContractNameAttribute.Of(type));
        var labels = type.GetCustomAttributes<LabelAttribute>(inherit: false).ToDictionary(l => l.Language, l => l.Text);
        Assert.Equal(en, labels["en"]);
        Assert.Equal(et, labels["et"]);
    }

    [Theory]
    [InlineData(typeof(CloseFiscalYear))]
    [InlineData(typeof(ReopenFiscalYear))]
    [InlineData(typeof(HardCloseFiscalYear))]
    [InlineData(typeof(ReverseYearEndClosing))]
    public void Every_field_of_the_year_end_commands_has_one_label_per_language(Type type)
    {
        foreach (var parameter in type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters().Where(p => p.Name != nameof(Command.CommandId)))
        {
            foreach (var language in Languages)
            {
                Assert.Single(parameter.GetCustomAttributes<LabelAttribute>(), l => l.Language == language && !string.IsNullOrWhiteSpace(l.Text));
            }
        }
    }

    [Fact]
    public void Reopen_and_hard_close_need_a_reason_and_hard_close_a_recent_sign_in()
    {
        // decisions 14 and 15; YE55 and YE61 run them.
        Assert.Equal(nameof(ReopenFiscalYear.Reason), typeof(ReopenFiscalYear).GetCustomAttribute<RequiresReasonAttribute>()?.Member);
        Assert.Equal(nameof(HardCloseFiscalYear.Reason), typeof(HardCloseFiscalYear).GetCustomAttribute<RequiresReasonAttribute>()?.Member);
        Assert.True(RequiresRecentSignInAttribute.IsOn(typeof(HardCloseFiscalYear)));
        Assert.False(RequiresRecentSignInAttribute.IsOn(typeof(CloseFiscalYear)));
        Assert.Null(typeof(CloseFiscalYear).GetCustomAttribute<RequiresReasonAttribute>());
    }

    // ---- errors -----------------------------------------------------------------------------------------------------

    private static FieldInfo[] ErrorFields() =>
        [.. typeof(YearEndErrors).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral)];

    [Fact]
    public void Errors_the_year_end_codes_are_exactly_the_specs()
    {
        var codes = ErrorFields().Select(f => (string)f.GetRawConstantValue()!).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(
            new[]
            {
                "ledger-setup.result-account-not-equity",
                "year-end.already-closed",
                "year-end.close-blocked",
                "year-end.last-period-closed",
                "year-end.last-period-soft-closed",
                "year-end.later-year-closed",
                "year-end.no-result-account",
                "year-end.not-closed",
                "year-end.nothing-to-reverse",
                "year-end.periods-not-closed",
                "year-end.person-only",
                "year-end.previous-year-not-hard-closed",
                "year-end.previous-year-open",
                "year-end.year-closed",
                "year-end.year-hard-closed",
                "year-end.year-not-found",
            },
            codes);
    }

    [Fact]
    public void Errors_every_code_has_an_english_and_an_estonian_text_and_next_step()
    {
        // "Every error has English and Estonian texts and a next step ([Text], [NextStep], #272)"; YEE10: "none" in the
        // suggestion column means no suggested command, not no next-step text.
        var problems = new List<string>();
        foreach (var field in ErrorFields())
        {
            var code = (string)field.GetRawConstantValue()!;
            var texts = field.GetCustomAttributes<TextAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal).ToArray();
            var steps = field.GetCustomAttributes<NextStepAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal).ToArray();
            if (!texts.SequenceEqual(Languages))
            {
                problems.Add($"{code}: texts in [{string.Join(", ", texts)}]");
            }

            if (!steps.SequenceEqual(Languages))
            {
                problems.Add($"{code}: next steps in [{string.Join(", ", steps)}]");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    public static TheoryData<string, string, string> GivenTexts() => new()
    {
        { YearEndErrors.CloseBlocked, "The fiscal year {from:date}–{to:date} cannot be closed yet: {count} step(s) are not done.", "Majandusaastat {from:date}–{to:date} ei saa veel sulgeda: {count} sammu on tegemata." },
        { YearEndErrors.PeriodsNotClosed, "{count} period(s) of the fiscal year {from:date}–{to:date} are not closed, the first starting {first:date}.", "Majandusaasta {from:date}–{to:date} {count} perioodi on sulgemata, esimene algab {first:date}." },
        { YearEndErrors.YearClosed, "The fiscal year {from:date}–{to:date} is closed; its periods cannot be reopened.", "Majandusaasta {from:date}–{to:date} on suletud; selle perioode ei saa uuesti avada." },
        { YearEndErrors.YearHardClosed, "The fiscal year {from:date}–{to:date} is hard-closed and can never be reopened.", "Majandusaasta {from:date}–{to:date} on lõplikult suletud ja seda ei saa enam avada." },
    };

    [Theory]
    [MemberData(nameof(GivenTexts))]
    public void Errors_the_texts_the_spec_gives_are_used_verbatim(string code, string en, string et)
    {
        var field = Assert.Single(ErrorFields(), f => (string)f.GetRawConstantValue()! == code);
        var texts = field.GetCustomAttributes<TextAttribute>().ToDictionary(t => t.Language, t => t.Text);

        Assert.Equal(en, texts["en"]);
        Assert.Equal(et, texts["et"]);
    }

    // ---- scopes (decision 15) ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("year-end.close")]
    [InlineData("year-end.reopen")]
    [InlineData("year-end.hard-close")]
    public void Scopes_the_year_end_commands_are_setup_admin_work(string contract) =>
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor(contract));

    // ---- the fiscal year list and record ------------------------------------------------------------------------------

    private static ReadScope Scope(InMemoryKernel kernel) => new(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

    private static QueryDefinition Query(InMemoryKernel kernel) =>
        kernel.Catalog.Queries.SingleOrDefault(q => q.Name == FiscalYearList)
        ?? throw new Xunit.Sdk.XunitException($"No query '{FiscalYearList}' is registered (spec year-end-close §9).");

    private static JsonElement[] Rows(InMemoryKernel kernel, string? status = null)
    {
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (status is not null)
        {
            filters["status"] = status;
        }

        var page = Query(kernel).Read(Scope(kernel), new QueryRequest(filters, null, 100), TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        return [.. page.Rows.Select(Wire)];
    }

    private static JsonElement? Record(InMemoryKernel kernel, string id)
    {
        var read = kernel.Catalog.RecordReads.SingleOrDefault(r => r.Entity == FiscalYearEntity)
            ?? throw new Xunit.Sdk.XunitException($"No record '{FiscalYearEntity}' is registered (spec year-end-close §9).");
        var snapshot = read.Read(Scope(kernel), id, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        return snapshot is null ? null : Wire(snapshot.Values);
    }

    private static JsonElement Wire(object value)
    {
        using var document = JsonDocument.Parse(KernelJson.Serialize(value));
        return document.RootElement.Clone();
    }

    private static JsonElement Member(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) ? value : throw new Xunit.Sdk.XunitException($"The row or record has no '{name}': {e}");

    private static string? Text(JsonElement e, string name) => Member(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static decimal? Amount(JsonElement e, string name) => Member(e, name) switch
    {
        { ValueKind: JsonValueKind.Number } v => v.GetDecimal(),
        { ValueKind: JsonValueKind.String } v => decimal.Parse(v.GetString()!, NumberStyles.Number, CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>closedBy as the wire shows it: the actor id, as text or as an actor object's id.</summary>
    private static string? ClosedBy(JsonElement e) => Member(e, "closedBy") switch
    {
        { ValueKind: JsonValueKind.String } v => v.GetString(),
        { ValueKind: JsonValueKind.Object } o => o.TryGetProperty("id", out var id) ? id.GetString() : null,
        _ => null,
    };

    private static DateTimeOffset? ClosedAt(JsonElement e) =>
        Member(e, "closedAt") is { ValueKind: JsonValueKind.String } v ? DateTimeOffset.Parse(v.GetString()!, CultureInfo.InvariantCulture) : null;

    [Fact]
    public void List_one_row_per_fiscal_year_oldest_first_with_status_closing_entry_result_and_who_closed_it_when()
    {
        // §9 "Fiscal year list"; decision 22: closedAt and closedBy come from the holding year-end.closed envelope.
        var books = WithChart(with2025: true);
        books.Given([.. CloseMonths(11, 2025), ResultAccount()]);
        books.Given(CloseYear(Y2025));
        books.Given(E1(), E2(), E3(), E4(), E5(), E7());
        books.Given(CloseMonths(11));
        var closeAt = new DateTimeOffset(2027, 2, 3, 9, 30, 0, TimeSpan.Zero);
        books.Clock.Now = closeAt;
        books.Given(CloseYear());

        var rows = Rows(books.Kernel);

        Assert.Equal(new[] { "2025-01-01", "2026-01-01", "2027-01-01" }, rows.Select(r => Text(r, "start")).ToArray());
        Assert.Equal(new[] { "2025-12-31", "2026-12-31", "2027-12-31" }, rows.Select(r => Text(r, "end")).ToArray());
        Assert.Equal(new[] { "closed", "closed", "open" }, rows.Select(r => Text(r, "status")).ToArray());
        Assert.Equal(new[] { null, "YE2026-12", null }, rows.Select(r => Text(r, "documentNo")).ToArray()); // 2025 closed with nothing to close
        Assert.Equal(400.00m, Amount(rows[1], "result"));
        Assert.Equal(0m, Amount(rows[0], "result"));
        Assert.Null(Amount(rows[2], "result"));
        Assert.Equal(closeAt, ClosedAt(rows[1]));
        Assert.Equal("test-user", ClosedBy(rows[1]));
        Assert.Null(ClosedAt(rows[2]));
    }

    [Fact]
    public void List_can_be_filtered_by_status()
    {
        var books = Closed();
        books.GivenAs(TestContexts.SignedIn(books.Kernel.UtcNow.AddMinutes(-2)), HardCloseYear());

        Assert.Equal(new[] { "2026-01-01" }, Rows(books.Kernel, "hard-closed").Select(r => Text(r, "start")).ToArray());
        Assert.Equal(new[] { "2027-01-01" }, Rows(books.Kernel, "open").Select(r => Text(r, "start")).ToArray());
        Assert.Empty(Rows(books.Kernel, "closed"));
    }

    [Fact]
    public void List_after_a_reopen_the_year_is_open_without_a_closing_entry_or_closing_time()
    {
        var books = Closed();
        books.Given(ReopenYear());

        var row = Assert.Single(Rows(books.Kernel), r => Text(r, "start") == "2026-01-01");

        Assert.Equal("open", Text(row, "status"));
        Assert.Null(Text(row, "documentNo"));
        Assert.Null(ClosedAt(row));
    }

    [Fact]
    public void List_after_a_second_close_closed_at_is_that_closes_commit_time()
    {
        var books = Closed();
        books.Given(ReopenYear());
        var second = new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);
        books.Clock.Now = second;
        books.GivenAs(TestContexts.AgentForUser, CloseYear());

        var row = Assert.Single(Rows(books.Kernel), r => Text(r, "start") == "2026-01-01");

        Assert.Equal(("closed", "YE2026-12/2"), (Text(row, "status"), Text(row, "documentNo")));
        Assert.Equal(second, ClosedAt(row));
        Assert.Equal("test-agent", ClosedBy(row));
    }

    [Fact]
    public void Record_fiscal_year_2026_shows_the_list_fields_and_a_hard_closed_year_keeps_its_closing_entry()
    {
        // §9 "Fiscal year record" (/records/fiscal-year/2026-01-01).
        var books = Closed();
        var record = Record(books.Kernel, "2026-01-01");
        Assert.NotNull(record);
        Assert.Equal(("2026-01-01", "2026-12-31", "closed", "YE2026-12"), (Text(record.Value, "start"), Text(record.Value, "end"), Text(record.Value, "status"), Text(record.Value, "documentNo")));
        Assert.Equal(400.00m, Amount(record.Value, "result"));

        books.GivenAs(TestContexts.SignedIn(books.Kernel.UtcNow.AddMinutes(-2)), HardCloseYear());
        var hard = Record(books.Kernel, "2026-01-01")!.Value;
        Assert.Equal(("hard-closed", "YE2026-12"), (Text(hard, "status"), Text(hard, "documentNo")));
    }

    [Fact]
    public void Record_an_open_year_without_year_end_events_is_found_and_a_date_that_is_no_year_start_is_not()
    {
        var books = Givens();

        var open = Record(books.Kernel, "2027-01-01");
        Assert.NotNull(open);
        Assert.Equal("open", Text(open.Value, "status"));
        Assert.Null(Record(books.Kernel, "2026-02-01"));
        Assert.Null(Record(books.Kernel, "2031-01-01"));
    }
}
