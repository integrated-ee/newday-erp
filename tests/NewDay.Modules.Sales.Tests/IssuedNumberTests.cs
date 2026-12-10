using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md §1 (IN1–IN19, #409): a sales invoice or credit memo issued elsewhere
/// keeps the number it was issued under (<c>issuedNo</c>), unique per company and never a number of the company's own
/// series; the series number is still drawn and stays the key; the record, the lists, search and the picker show it.
/// </summary>
public sealed class IssuedNumberTests
{
    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000409b2"));

    private static readonly CommandContext InB = TestContexts.Default with { Company = CompanyB };

    private static PostSalesInvoice Issued(string? issuedNo, decimal price = 100.00m) =>
        new(Id(), CustomerC, Nov5, [Line(1m, price)], IssuedNo: issuedNo);

    private static PostSalesCreditMemo Credit(string invoiceNo, string? issuedNo = null) =>
        new(Id(), invoiceNo, new DateOnly(2026, 11, 20), IssuedNo: issuedNo);

    private static InMemoryKernel Kernel(params Command[] more) => NewKernel(null, [NewCustomer(), .. more]);

    private static ExecutionResult Try(InMemoryKernel kernel, Command command, CommandContext? context = null) =>
        kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));

    private static SalesInvoicePosted Invoice(ExecutionResult result) => Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());

    private static SalesCreditMemoPosted Memo(ExecutionResult result) => Assert.Single(result.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>());

    /// <summary>The single error of a refused result, which wrote nothing and drew no number.</summary>
    private static TypedError Refused(ExecutionResult result, string code)
    {
        Assert.False(result.Committed, $"expected {code}, but it committed");
        Assert.Empty(result.Numbers);
        return Assert.Single(result.Errors, e => e.Code == code);
    }

    private static void AssertArgs(TypedError error, params (string Name, string Value)[] args)
    {
        Assert.NotNull(error.Args);
        foreach (var (name, value) in args)
        {
            Assert.True(error.Args!.TryGetValue(name, out var actual), $"{error.Code} must carry arg '{name}'.");
            Assert.Equal(value, actual);
        }
    }

    private static ReadScope Scope(InMemoryKernel kernel) => new(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

    private static async Task<object> RecordAsync(InMemoryKernel kernel, string entity, string id) =>
        (await Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity).Read(Scope(kernel), id, Ct)
            ?? throw new InvalidOperationException($"{entity}/{id} has no record.")).Values;

    // --- IN1–IN3 the input ----------------------------------------------------------------------------------------

    [Fact]
    public void IN1_an_invoice_issued_elsewhere_keeps_its_issued_number_and_still_draws_SI_1_as_its_key()
    {
        // [SCENARIO] IN1.
        var kernel = Kernel();

        var result = Run(kernel, TestContexts.Default, V1Invoice() with { IssuedNo = "MA2600040" });

        var posted = Invoice(result);
        Assert.Equal(("SI-1", "MA2600040"), (posted.No, posted.IssuedNo));
        Assert.Equal(["SI-1"], result.Numbers.Select(n => n.Value));
        Assert.Equal("MA2600040", kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice.IssuedNo);
        Assert.Equal("SI-1", Entry(kernel, "SI-1").Entry.DocumentNo);

        // Everything else is V1's event: the issued number is the only difference.
        Assert.Equal(Json(SalesInvoiceTests.V1Posted() with { IssuedNo = "MA2600040" }), Json(posted));
    }

    [Fact]
    public void IN2_the_issued_number_is_trimmed_and_white_space_means_none()
    {
        // [SCENARIO] IN2.
        var kernel = Kernel();

        Assert.Equal("MA2600040", Invoice(Run(kernel, TestContexts.Default, Issued(" MA2600040 "))).IssuedNo);
        var blank = Invoice(Run(kernel, TestContexts.Default, Issued("   ")));

        Assert.Equal(("SI-2", (string?)null), (blank.No, blank.IssuedNo));
    }

    [Fact]
    public void IN3_an_issued_number_over_50_characters_is_refused_50_posts()
    {
        // [SCENARIO] IN3.
        var kernel = Kernel();

        var error = Refused(Try(kernel, Issued(new string('A', 51))), SalesErrors.IssuedNoTooLong);
        Assert.Equal(("issuedNo", "max-length"), (error.Field, error.Rule));
        AssertArgs(error, ("max", "50"));

        var posted = Invoice(Run(kernel, TestContexts.Default, Issued(" " + new string('A', 50) + " ")));
        Assert.Equal(("SI-1", new string('A', 50)), (posted.No, posted.IssuedNo));
    }

    // --- IN4–IN8 unique per company, never a series number ---------------------------------------------------------

    [Fact]
    public void IN4_a_duplicate_issued_number_is_refused_naming_the_invoice_case_insensitive_and_draws_no_number()
    {
        // [SCENARIO] IN4.
        var kernel = Kernel(Issued("MA2600040"));
        var log = kernel.Log.Count;

        foreach (var again in new[] { "MA2600040", "ma2600040", " Ma2600040" })
        {
            var error = Refused(Try(kernel, Issued(again)), SalesErrors.IssuedNoDuplicate);
            Assert.Equal(("issuedNo", "issued-no-unique"), (error.Field, error.Rule));
            AssertArgs(error, ("issuedNo", again.Trim()), ("no", "SI-1"));
        }

        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal("SI-2", Invoice(Run(kernel, TestContexts.Default, Issued(null))).No);
    }

    [Fact]
    public void IN5_invoices_and_credit_memos_share_one_set_of_issued_numbers()
    {
        // [SCENARIO] IN5: SC-1 has MA2600050; neither an invoice nor another credit memo may take it.
        var kernel = Kernel(Issued("MA2600040"), Issued(null), Issued(null));
        Run(kernel, TestContexts.Default, Credit("SI-1", "MA2600050"));

        AssertArgs(Refused(Try(kernel, Issued("MA2600050")), SalesErrors.IssuedNoDuplicate), ("no", "SC-1"));
        AssertArgs(Refused(Try(kernel, Credit("SI-2", "ma2600050")), SalesErrors.IssuedNoDuplicate), ("no", "SC-1"));

        // An invoice's issued number blocks a credit memo too, while the invoice is not credited.
        Run(kernel, TestContexts.Default, Issued("MA2600041"));
        AssertArgs(Refused(Try(kernel, Credit("SI-3", "MA2600041")), SalesErrors.IssuedNoDuplicate), ("no", "SI-4"));
    }

    [Theory]
    [InlineData("SI-5", "SI")]
    [InlineData("si-12", "SI")]
    [InlineData("SC-3", "SC")]
    [InlineData("SI-0007", "SI")]
    public void IN6_a_number_the_companys_own_series_can_draw_is_refused(string issuedNo, string series)
    {
        // [SCENARIO] IN6: the series' prefix followed by digits only, case-insensitive, whether or not it was drawn yet.
        var kernel = Kernel();

        var error = Refused(Try(kernel, Issued(issuedNo)), SalesErrors.IssuedNoSeriesNumber);

        Assert.Equal(("issuedNo", "issued-no-not-series"), (error.Field, error.Rule));
        AssertArgs(error, ("issuedNo", issuedNo), ("series", series));
    }

    [Theory]
    [InlineData("SI-5A")]
    [InlineData("SI-")]
    [InlineData("MA2600040")]
    [InlineData("2026/40")]
    public void IN6_anything_the_series_cannot_draw_posts(string issuedNo)
    {
        var posted = Invoice(Run(Kernel(), TestContexts.Default, Issued(issuedNo)));

        Assert.Equal(("SI-1", issuedNo), (posted.No, posted.IssuedNo));
    }

    [Fact]
    public void IN6_a_credit_memo_may_not_take_a_series_number_either()
    {
        var kernel = Kernel(Issued(null));

        AssertArgs(Refused(Try(kernel, Credit("SI-1", "SI-9")), SalesErrors.IssuedNoSeriesNumber), ("series", "SI"));
    }

    [Fact]
    public void IN7_a_credited_invoice_frees_its_issued_number()
    {
        // [SCENARIO] IN7: the migration mistake is credited and the invoice posted again under the same number.
        var kernel = Kernel(Issued("MA2600040"));
        Run(kernel, TestContexts.Default, Credit("SI-1"));

        var again = Invoice(Run(kernel, TestContexts.Default, Issued("MA2600040")));

        Assert.Equal(("SI-2", "MA2600040"), (again.No, again.IssuedNo));
        AssertArgs(Refused(Try(kernel, Issued("MA2600040")), SalesErrors.IssuedNoDuplicate), ("no", "SI-2"));
    }

    [Fact]
    public void IN8_another_company_may_use_the_same_issued_number()
    {
        // [SCENARIO] IN8.
        var kernel = Kernel(Issued("MA2600040"));
        Given(kernel, InB,
            new CreateCompany(Id(), CompanyB.Value, "Beta OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
            NewCustomer());

        var posted = Invoice(Run(kernel, InB, Issued("MA2600040")));

        Assert.Equal(("SI-1", "MA2600040"), (posted.No, posted.IssuedNo));
    }

    // --- IN9, IN10 simulate and retry -------------------------------------------------------------------------------

    [Fact]
    public void IN9_a_simulation_shows_the_issued_number_writes_nothing_and_reserves_nothing()
    {
        // [SCENARIO] IN9.
        var kernel = Kernel();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Issued("MA2600040")));

        Assert.Equal(("SI-1", "MA2600040"), (Invoice(simulated).No, Invoice(simulated).IssuedNo));
        Assert.Equal(log, kernel.Log.Count);
        var posted = Invoice(Run(kernel, TestContexts.Default, Issued("MA2600040")));
        Assert.Equal(("SI-1", "MA2600040"), (posted.No, posted.IssuedNo));
    }

    [Fact]
    public void IN9_a_simulated_duplicate_is_refused_as_execute_would()
    {
        var kernel = Kernel(Issued("MA2600040"));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Issued("MA2600040")));

        Assert.Equal(SalesErrors.IssuedNoDuplicate, Assert.Single(simulated.Errors).Code);
    }

    [Fact]
    public void IN10_a_retry_of_the_same_command_is_the_stored_result_not_a_duplicate_issued_number()
    {
        // [SCENARIO] IN10.
        var kernel = Kernel();
        var command = Issued("MA2600040");
        Run(kernel, TestContexts.Default, command);
        var log = kernel.Log.Count;

        var retry = Try(kernel, command);

        Assert.True(retry.Committed && retry.Duplicate, Json(retry.Errors));
        Assert.Empty(retry.Errors);
        Assert.Equal(("SI-1", "MA2600040"), (Invoice(retry).No, Invoice(retry).IssuedNo));
        Assert.Equal(log, kernel.Log.Count);
    }

    // --- IN11, IN12 credit memos and records ------------------------------------------------------------------------

    [Fact]
    public void IN11_a_credit_memo_has_its_own_issued_number_or_none()
    {
        // [SCENARIO] IN11.
        var kernel = Kernel(Issued("MA2600040"), Issued("MA2600041"));

        var sc1 = Memo(Run(kernel, TestContexts.Default, Credit("SI-1", " MA2600050 ")));
        var sc2 = Memo(Run(kernel, TestContexts.Default, Credit("SI-2")));

        Assert.Equal(("SC-1", "MA2600050"), (sc1.No, sc1.IssuedNo));
        Assert.Equal(("SC-2", (string?)null), (sc2.No, sc2.IssuedNo));
        Assert.Equal("MA2600050", kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-1"))!.CreditMemo.IssuedNo);
    }

    [Fact]
    public async Task IN12_the_records_show_the_issued_numbers()
    {
        // [SCENARIO] IN12.
        var kernel = Kernel(Issued("MA2600040"), Issued("MA2600041"), Issued(null), Credit("SI-1", "MA2600050"), Credit("SI-2"));

        var si1 = Assert.IsType<SalesInvoiceView>(await RecordAsync(kernel, SalesReadNames.Invoice, "SI-1"));
        var si3 = Assert.IsType<SalesInvoiceView>(await RecordAsync(kernel, SalesReadNames.Invoice, "SI-3"));
        var sc1 = Assert.IsType<SalesCreditMemoView>(await RecordAsync(kernel, SalesReadNames.CreditMemo, "SC-1"));
        var sc2 = Assert.IsType<SalesCreditMemoView>(await RecordAsync(kernel, SalesReadNames.CreditMemo, "SC-2"));

        Assert.Equal(("SI-1", "MA2600040"), (si1.Number, si1.IssuedNo));
        Assert.Null(si3.IssuedNo);
        Assert.Equal(("MA2600050", "MA2600040"), (sc1.IssuedNo, sc1.InvoiceIssuedNo));
        Assert.Equal(((string?)null, "MA2600041"), (sc2.IssuedNo, sc2.InvoiceIssuedNo));
    }

    // --- IN13 lists, search and the picker ----------------------------------------------------------------------------

    [Fact]
    public async Task IN13_the_lists_carry_the_issued_number_and_search_finds_a_document_by_it()
    {
        // [SCENARIO] IN13.
        var kernel = Kernel(Issued("MA2600040"), Issued("MA2600041"), Issued(null), Credit("SI-3", "MA2600050"));

        var all = ListReads.All<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, ListReads.Request(50));
        Assert.Equal(
            [("SI-1", "MA2600040"), ("SI-2", "MA2600041"), ("SI-3", null)],
            all.OrderBy(r => r.Number, StringComparer.Ordinal).Select(r => (r.Number, r.IssuedNo)).ToArray());

        string[] Found(string q) => [.. ListReads.All<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, ListReads.Request(50, q: q)).Select(r => r.Number).Order(StringComparer.Ordinal)];
        Assert.Equal(["SI-2"], Found("MA2600041"));
        Assert.Equal(["SI-1", "SI-2"], Found("ma26000"));
        Assert.Equal(["SI-3"], Found("SI-3"));

        var memos = ListReads.All<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, ListReads.Request(50, q: "MA2600050"));
        Assert.Equal([("SC-1", "MA2600050")], memos.Select(r => (r.Number, r.IssuedNo)).ToArray());

        var options = await Assert.Single(kernel.Catalog.Lookups, l => l.Entity == SalesReadNames.Invoice).Search(Scope(kernel), "MA2600041", LookupDefinition.DefaultLimit, Ct);
        Assert.Equal(["SI-2"], options.Select(o => o.Id));
    }

    // --- IN7a a credit memo may not take its own invoice's issued number (spec open question 10) ------------------------

    [Theory]
    [InlineData("MA2600040")]
    [InlineData("ma2600040")]
    public void IN7a_a_credit_memo_giving_its_invoices_issued_number_is_refused_naming_the_invoice(string issuedNo)
    {
        // [SCENARIO] IN7a: SI-1 still holds MA2600040 when its credit memo posts.
        var kernel = Kernel(Issued("MA2600040"));
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Credit("SI-1", issuedNo)));
        var error = Refused(Try(kernel, Credit("SI-1", issuedNo)), SalesErrors.IssuedNoDuplicate);

        Assert.Equal(("issuedNo", "issued-no-unique"), (error.Field, error.Rule));
        AssertArgs(error, ("no", "SI-1"));
        Assert.Equal(Json(simulated.Errors), Json(new[] { error }));
        Assert.Equal(log, kernel.Log.Count);

        // Without one it posts as SC-1 (no number was drawn by the refusals) and frees MA2600040.
        var memo = Memo(Run(kernel, TestContexts.Default, Credit("SI-1")));
        Assert.Equal(("SC-1", (string?)null), (memo.No, memo.IssuedNo));
        Assert.Equal("MA2600040", Invoice(Run(kernel, TestContexts.Default, Issued("MA2600040"))).IssuedNo);
    }

    // --- IN2a normalisation: NFC, format characters removed, then trimmed (#409 review m4) --------------------------------

    private const string Composed = "M\u00C42600040";

    private const string Decomposed = "MA\u03082600040";

    [Fact]
    public void IN2a_a_decomposed_and_a_composed_letter_are_the_same_issued_number_and_stored_composed()
    {
        // [SCENARIO] IN2a: NFC before comparing and storing.
        var kernel = Kernel();

        var first = Invoice(Run(kernel, TestContexts.Default, Issued(Decomposed)));
        Assert.Equal(Composed, first.IssuedNo);
        Assert.Equal(Composed, kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice.IssuedNo);

        AssertArgs(Refused(Try(kernel, Issued(Composed)), SalesErrors.IssuedNoDuplicate), ("no", "SI-1"));
        AssertArgs(Refused(Try(kernel, Issued(Decomposed.ToLowerInvariant())), SalesErrors.IssuedNoDuplicate), ("no", "SI-1"));
    }

    [Theory]
    [InlineData("MA2600040\u200B")]
    [InlineData("\u200BMA2600040")]
    [InlineData("MA26\u200B00040")]
    [InlineData("\uFEFF MA2600040 \u2060")]
    public void IN2a_format_characters_are_removed_so_the_number_collides_and_is_stored_without_them(string entered)
    {
        // [SCENARIO] IN2a: Unicode Cf (zero-width space, joiner, BOM) removed before trimming.
        var stored = Kernel();
        Assert.Equal("MA2600040", Invoice(Run(stored, TestContexts.Default, Issued(entered))).IssuedNo);

        var kernel = Kernel(Issued("MA2600040"));
        AssertArgs(Refused(Try(kernel, Issued(entered)), SalesErrors.IssuedNoDuplicate), ("no", "SI-1"));
    }

    [Fact]
    public void IN2a_only_format_characters_and_spaces_mean_none()
    {
        var posted = Invoice(Run(Kernel(), TestContexts.Default, Issued("\u200B \u2060 ")));

        Assert.Equal(("SI-1", (string?)null), (posted.No, posted.IssuedNo));
    }

    [Fact]
    public void IN2a_the_length_is_counted_after_normalisation()
    {
        // 50 decomposed Ä (100 UTF-16 units) are 50 characters after NFC; zero-width spaces do not count.
        var kernel = Kernel();
        var fifty = string.Concat(Enumerable.Repeat("A\u0308", 50));

        Assert.Equal(new string('\u00C4', 50), Invoice(Run(kernel, TestContexts.Default, Issued(fifty))).IssuedNo);
        Assert.Equal(new string('B', 50), Invoice(Run(kernel, TestContexts.Default, Issued(new string('B', 50) + "\u200B\u200B"))).IssuedNo);
        AssertArgs(Refused(Try(kernel, Issued(fifty + "A\u0308")), SalesErrors.IssuedNoTooLong), ("max", "50"));
    }

    [Fact]
    public void IN2a_a_credit_memo_is_normalised_the_same_way()
    {
        var kernel = Kernel(Issued(null), Issued("MA2600050"));
        Run(kernel, TestContexts.Default, Credit("SI-2"));

        var memo = Memo(Run(kernel, TestContexts.Default, Credit("SI-1", "MA2600050\u200B")));

        Assert.Equal("MA2600050", memo.IssuedNo);
        AssertArgs(Refused(Try(kernel, Issued("ma2600050")), SalesErrors.IssuedNoDuplicate), ("no", "SC-2"));
    }

    // --- IN16, IN17 replay and old events -----------------------------------------------------------------------------

    [Fact]
    public void IN16_replay_rebuilds_the_states_and_the_uniqueness()
    {
        // [SCENARIO] IN16.
        var kernel = Kernel(Issued("MA2600040"), Issued("MA2600041"), Credit("SI-1", "MA2600050"));
        ReplayAssert.RebuildsIdenticalState(kernel);

        var replayed = kernel.Replay();

        AssertArgs(Refused(Try(replayed, Issued("MA2600041")), SalesErrors.IssuedNoDuplicate), ("no", "SI-2"));
        AssertArgs(Refused(Try(replayed, Issued("MA2600050")), SalesErrors.IssuedNoDuplicate), ("no", "SC-1"));
        Assert.Equal("MA2600040", Invoice(Run(replayed, TestContexts.Default, Issued("MA2600040"))).IssuedNo);
    }

    [Fact]
    public void IN17_an_event_and_state_stored_without_an_issued_number_read_with_null()
    {
        // [SCENARIO] IN17: the member is optional in the same contract (party-snapshot decision 5).
        var posted = SalesInvoiceTests.V1Posted();
        var stored = JsonNode.Parse(JsonSerializer.Serialize(posted, KernelJson.Options))!.AsObject();
        stored.Remove("issuedNo");
        var state = JsonNode.Parse(JsonSerializer.Serialize(new SalesInvoiceState(posted, null), KernelJson.Options))!.AsObject();
        state["invoice"]!.AsObject().Remove("issuedNo");

        var read = JsonSerializer.Deserialize<SalesInvoicePosted>(stored.ToJsonString(), KernelJson.Options)!;
        var readState = JsonSerializer.Deserialize<SalesInvoiceState>(state.ToJsonString(), KernelJson.Options)!;

        Assert.Null(read.IssuedNo);
        Assert.Equal(Json(posted), Json(read));
        Assert.Null(readState.Invoice.IssuedNo);
    }

    // --- IN18, IN19 views ----------------------------------------------------------------------------------------------

    private static Dictionary<string, JsonElement> Views(InMemoryKernel kernel) =>
        kernel.Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static string?[] Columns(JsonElement view) => [.. view.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("field").GetString())];

    [Fact]
    public void IN18_the_list_views_show_the_issued_number_after_the_number()
    {
        // [SCENARIO] IN18.
        var views = Views(Kernel());

        Assert.Equal(["number", "issuedNo", "customerName", "postingDate", "dueDate", "total", "status"], Columns(views[SalesReadNames.InvoiceList]));
        Assert.Equal(["number", "issuedNo", "invoiceNo", "customerName", "postingDate", "total"], Columns(views[SalesReadNames.CreditMemoList]));
    }

    [Fact]
    public void IN19_the_designed_forms_do_not_offer_the_issued_number()
    {
        // [SCENARIO] IN19: for migration and import; the generated command form and MCP carry it.
        var views = Views(Kernel());

        foreach (var form in new[] { "sales.invoice", "sales.credit-memo" })
        {
            var fields = views[form].GetProperty("sections").EnumerateArray()
                .SelectMany(s => s.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()));
            Assert.DoesNotContain("issuedNo", fields);
        }
    }
}
