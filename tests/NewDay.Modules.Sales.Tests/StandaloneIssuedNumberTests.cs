using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md §2b (IN-SCM1–IN-SCM11, IN-SCM18, IN-SCM19, #423): a standalone sales
/// credit memo (<c>sales.post-standalone-credit-memo</c>, #405) keeps the number it was issued under elsewhere, with the
/// rules of <c>sales.post-credit-memo</c> (#409); it shares one namespace with invoices and credit memos, and a reversal
/// keeps the number on the reversed document and does not free it (decision S3).
/// </summary>
public sealed class StandaloneIssuedNumberTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);
    private static readonly DateOnly Nov25 = new(2026, 11, 25);
    private static readonly DateOnly OriginalDate = new(2025, 10, 15);
    private const string Original = "2025-0142";
    private const string Reversed = "sales.credit-memo-reversed";

    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000423b2"));

    private static readonly CommandContext InB = TestContexts.Default with { Company = CompanyB };

    /// <summary>SCM40 (C, 20 Nov, original 2025-0142 of 15 Oct 2025, 1 × 100.00 SERVICES) with <paramref name="issuedNo"/>.</summary>
    private static PostStandaloneSalesCreditMemo Standalone(string? issuedNo, Guid? commandId = null) =>
        new(commandId ?? Id(), CustomerC, Nov20, Original, [Line(1m, 100.00m)], OriginalInvoiceDate: OriginalDate) { IssuedNo = issuedNo };

    private static PostSalesInvoice Issued(string? issuedNo) => new(Id(), CustomerC, Nov5, [Line(1m, 100.00m)], IssuedNo: issuedNo);

    private static PostSalesCreditMemo Credit(string invoiceNo, string? issuedNo = null) => new(Id(), invoiceNo, Nov20, IssuedNo: issuedNo);

    private static ReverseSalesCreditMemo Reverse(string creditMemoNo, DateOnly postingDate) => new(Id(), creditMemoNo, postingDate);

    private static InMemoryKernel Kernel(params Command[] more) => NewKernel(null, [NewCustomer(), .. more]);

    private static ExecutionResult Try(InMemoryKernel kernel, Command command, CommandContext? context = null) =>
        kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));

    private static SalesCreditMemoPosted Memo(ExecutionResult result) =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>());

    private static SalesInvoicePosted Invoice(ExecutionResult result) =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());

    private static SalesCreditMemoState MemoState(InMemoryKernel kernel, string no) =>
        kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, no)) ?? throw new InvalidOperationException($"{no} has no state.");

    /// <summary>The single error of a refused result, which wrote nothing and drew no number.</summary>
    private static TypedError Refused(InMemoryKernel kernel, Command command, string code)
    {
        var log = kernel.Log.Count;
        var sc = kernel.LastSequence(Company, SalesNumberSeries.CreditMemo);
        var result = Try(kernel, command);

        Assert.False(result.Committed, $"expected {code}, but it committed");
        Assert.Empty(result.Numbers);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(sc, kernel.LastSequence(Company, SalesNumberSeries.CreditMemo));
        var error = Assert.Single(result.Errors);
        Assert.Equal(code, error.Code);
        return error;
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

    private static void AssertDuplicateOf(InMemoryKernel kernel, Command command, string entered, string holder)
    {
        var error = Refused(kernel, command, SalesErrors.IssuedNoDuplicate);
        Assert.Equal(("issuedNo", "issued-no-unique"), (error.Field, error.Rule));
        AssertArgs(error, ("issuedNo", entered.Trim()), ("no", holder));
    }

    private static ReadScope Scope(InMemoryKernel kernel) => new(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

    private static async Task<SalesCreditMemoView> RecordAsync(InMemoryKernel kernel, string no) =>
        Assert.IsType<SalesCreditMemoView>((await Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == SalesReadNames.CreditMemo).Read(Scope(kernel), no, Ct)
            ?? throw new InvalidOperationException($"sales-credit-memo/{no} has no record.")).Values);

    // --- IN-SCM1 the member ---------------------------------------------------------------------------------------

    [Fact]
    public void IN_SCM1_a_standalone_credit_memo_keeps_its_issued_number_and_still_draws_SC_1_as_its_key()
    {
        // [SCENARIO] IN-SCM1.
        var kernel = Kernel();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Standalone("MA2600060")));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(("SC-1", "MA2600060"), (Memo(simulated).No, Memo(simulated).IssuedNo));

        var result = Run(kernel, TestContexts.Default, Standalone("MA2600060"));

        var posted = Memo(result);
        Assert.Equal(("SC-1", "MA2600060", (string?)null, Original), (posted.No, posted.IssuedNo, posted.InvoiceNo, posted.OriginalInvoiceNo));
        Assert.Equal(["SC-1"], result.Numbers.Select(n => n.Value));
        Assert.Equal("MA2600060", MemoState(kernel, "SC-1").CreditMemo.IssuedNo);
        Assert.Equal("SC-1", Entry(kernel, "SC-1").Entry.DocumentNo);
        Assert.DoesNotContain(Entry(kernel, "SC-1").Entry.Lines, l => l.Description is not null && l.Description.Contains("MA2600060", StringComparison.Ordinal));
        Assert.Equal(Json(Memo(simulated)), Json(posted));

        // Everything else is SCM40's: the issued number is the only difference.
        var without = Memo(Run(Kernel(), TestContexts.Default, Standalone(null)));
        Assert.Null(without.IssuedNo);
        Assert.Equal(Json(without), Json(posted with { IssuedNo = null }));
    }

    // --- IN-SCM2, IN-SCM3 the input, as on sales.post-credit-memo ----------------------------------------------------

    [Fact]
    public void IN_SCM2_the_issued_number_is_normalised_and_white_space_means_none()
    {
        // [SCENARIO] IN-SCM2.
        var kernel = Kernel();

        Assert.Equal("MA2600060", Memo(Run(kernel, TestContexts.Default, Standalone(" MA2600060 "))).IssuedNo);
        var blank = Memo(Run(kernel, TestContexts.Default, Standalone("   ")));
        Assert.Equal(("SC-2", (string?)null), (blank.No, blank.IssuedNo));
        Assert.Equal("MA2600061", Memo(Run(kernel, TestContexts.Default, Standalone("MA2600061​"))).IssuedNo);
        Assert.Equal("MÄ2600062", Memo(Run(kernel, TestContexts.Default, Standalone("MÄ2600062"))).IssuedNo);
        Assert.Equal("MÄ2600062", MemoState(kernel, "SC-4").CreditMemo.IssuedNo);
    }

    [Fact]
    public void IN_SCM2_an_issued_number_over_50_characters_is_refused_and_draws_no_number_50_posts()
    {
        // [SCENARIO] IN-SCM2.
        var kernel = Kernel();

        var error = Refused(kernel, Standalone(new string('A', 51)), SalesErrors.IssuedNoTooLong);
        Assert.Equal(("issuedNo", "max-length"), (error.Field, error.Rule));
        AssertArgs(error, ("max", "50"));

        var posted = Memo(Run(kernel, TestContexts.Default, Standalone(" " + new string('A', 50) + " ")));
        Assert.Equal(("SC-1", new string('A', 50)), (posted.No, posted.IssuedNo));
    }

    [Theory]
    [InlineData("SC-3", "SC")]
    [InlineData("si-12", "SI")]
    [InlineData("sc-0007", "SC")]
    public void IN_SCM3_a_number_the_companys_own_series_can_draw_is_refused(string issuedNo, string series)
    {
        // [SCENARIO] IN-SCM3.
        var error = Refused(Kernel(), Standalone(issuedNo), SalesErrors.IssuedNoSeriesNumber);

        Assert.Equal(("issuedNo", "issued-no-not-series"), (error.Field, error.Rule));
        AssertArgs(error, ("issuedNo", issuedNo), ("series", series));
    }

    [Theory]
    [InlineData("SC-3A")]
    [InlineData("SC-")]
    [InlineData("2026/60")]
    public void IN_SCM3_anything_the_series_cannot_draw_posts(string issuedNo)
    {
        var posted = Memo(Run(Kernel(), TestContexts.Default, Standalone(issuedNo)));

        Assert.Equal(("SC-1", issuedNo), (posted.No, posted.IssuedNo));
    }

    // --- IN-SCM4–IN-SCM8 one namespace per company ----------------------------------------------------------------------

    [Theory]
    [InlineData("MA2600040", "SI-1")]
    [InlineData("ma2600040", "SI-1")]
    [InlineData(" MA2600050", "SC-1")]
    [InlineData("ma2600050​", "SC-1")]
    public void IN_SCM4_a_standalone_credit_memo_may_not_take_a_number_an_invoice_or_a_credit_memo_holds(string issuedNo, string holder)
    {
        // [SCENARIO] IN-SCM4: SI-1 MA2600040 (not credited); SI-2 credited by SC-1 with MA2600050.
        var kernel = Kernel(Issued("MA2600040"), Issued(null), Credit("SI-2", "MA2600050"));

        var error = Refused(kernel, Standalone(issuedNo), SalesErrors.IssuedNoDuplicate);

        Assert.Equal(("issuedNo", "issued-no-unique"), (error.Field, error.Rule));
        AssertArgs(error, ("no", holder));

        // Nothing was drawn: the next standalone credit memo is SC-2.
        Assert.Equal("SC-2", Memo(Run(kernel, TestContexts.Default, Standalone(null))).No);
    }

    [Fact]
    public void IN_SCM5_a_standalone_credit_memos_issued_number_blocks_invoices_credit_memos_and_other_standalone_ones()
    {
        // [SCENARIO] IN-SCM5.
        var kernel = Kernel(Issued(null), Standalone("MA2600060"));

        AssertDuplicateOf(kernel, Issued("MA2600060"), "MA2600060", "SC-1");
        AssertDuplicateOf(kernel, Credit("SI-1", "ma2600060"), "ma2600060", "SC-1");
        AssertDuplicateOf(kernel, Standalone(" MA2600060"), " MA2600060", "SC-1");

        // SI-1 is still open and SI-2 / SC-2 are the next numbers: the refusals drew none.
        Assert.Equal("SC-2", Memo(Run(kernel, TestContexts.Default, Credit("SI-1"))).No);
        Assert.Equal("SI-2", Invoice(Run(kernel, TestContexts.Default, Issued(null))).No);
    }

    [Fact]
    public void IN_SCM6_a_credited_invoice_frees_its_issued_number_for_a_standalone_credit_memo()
    {
        // [SCENARIO] IN-SCM6.
        var kernel = Kernel(Issued("MA2600040"), Credit("SI-1"));

        var posted = Memo(Run(kernel, TestContexts.Default, Standalone("MA2600040")));

        Assert.Equal(("SC-2", "MA2600040"), (posted.No, posted.IssuedNo));
        AssertDuplicateOf(kernel, Issued("MA2600040"), "MA2600040", "SC-2");
    }

    [Fact]
    public void IN_SCM7_another_company_may_use_the_same_issued_number()
    {
        // [SCENARIO] IN-SCM7.
        var kernel = Kernel(Standalone("MA2600060"));
        Given(kernel, InB,
            new CreateCompany(Id(), CompanyB.Value, "Beta OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
            NewCustomer());

        var posted = Memo(Run(kernel, InB, Standalone("MA2600060")));

        Assert.Equal(("SC-1", "MA2600060"), (posted.No, posted.IssuedNo));
    }

    [Fact]
    public void IN_SCM8_a_retry_is_the_stored_result_and_a_new_command_id_with_the_same_content_is_refused()
    {
        // [SCENARIO] IN-SCM8.
        var kernel = Kernel();
        var command = Standalone("MA2600060");
        Run(kernel, TestContexts.Default, command);
        var log = kernel.Log.Count;

        var retry = Try(kernel, command);

        Assert.True(retry.Committed && retry.Duplicate, Json(retry.Errors));
        Assert.Empty(retry.Errors);
        Assert.Equal(("SC-1", "MA2600060"), (Memo(retry).No, Memo(retry).IssuedNo));
        Assert.Equal(log, kernel.Log.Count);

        AssertDuplicateOf(kernel, command with { CommandId = Id() }, "MA2600060", "SC-1");
    }

    [Fact]
    public void IN_SCM8_a_simulated_duplicate_is_refused_as_execute_would()
    {
        var kernel = Kernel(Issued("MA2600040"));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Standalone("MA2600040")));
        var executed = Try(kernel, Standalone("MA2600040"));

        Assert.Equal(SalesErrors.IssuedNoDuplicate, Assert.Single(simulated.Errors).Code);
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
    }

    // --- IN-SCM9, IN-SCM10 the reversal keeps the number and does not free it ---------------------------------------------

    [Fact]
    public async Task IN_SCM9_the_reversal_carries_the_issued_number_and_the_reversed_credit_memo_keeps_it()
    {
        // [SCENARIO] IN-SCM9.
        var kernel = Kernel(Standalone("MA2600060"));

        var result = Run(kernel, TestContexts.Default, Reverse("SC-1", Nov25));

        var reversed = Assert.Single(result.Events, e => ContractNameAttribute.Of(e.Event.GetType()) == Reversed);
        Assert.Equal(SalesStreams.CreditMemo(Company, "SC-1"), reversed.Stream);
        var json = JsonNode.Parse(Json(reversed.Event))!.AsObject();
        Assert.True(json.ContainsKey("issuedNo"), "sales.credit-memo-reversed must carry the credit memo's issuedNo (decision S4).");
        Assert.Equal(("SC-1", "MA2600060"), ((string?)json["no"], (string?)json["issuedNo"]));

        var state = MemoState(kernel, "SC-1");
        Assert.Equal(("MA2600060", (DateOnly?)Nov25), (state.CreditMemo.IssuedNo, state.ReversedOn));

        var record = await RecordAsync(kernel, "SC-1");
        Assert.Equal(("MA2600060", "reversed", (DateOnly?)Nov25), (record.IssuedNo, record.Status, record.ReversedOn));
    }

    [Fact]
    public void IN_SCM9_the_reversal_of_a_credit_memo_without_an_issued_number_carries_null()
    {
        var kernel = Kernel(Standalone(null));

        var result = Run(kernel, TestContexts.Default, Reverse("SC-1", Nov25));

        var json = JsonNode.Parse(Json(Assert.Single(result.Events, e => ContractNameAttribute.Of(e.Event.GetType()) == Reversed).Event))!.AsObject();
        Assert.True(json.ContainsKey("issuedNo"), "sales.credit-memo-reversed must have the issuedNo member (decision S4).");
        Assert.Null(json["issuedNo"]);
    }

    [Fact]
    public void IN_SCM10_a_reversed_standalone_credit_memo_still_holds_its_issued_number_also_after_replay()
    {
        // [SCENARIO] IN-SCM10 (decision S3: a reversal does not free the number).
        var kernel = Kernel(Issued(null), Standalone("MA2600060"), Reverse("SC-1", Nov25));

        AssertDuplicateOf(kernel, Issued("MA2600060"), "MA2600060", "SC-1");
        AssertDuplicateOf(kernel, Credit("SI-1", "ma2600060"), "ma2600060", "SC-1");
        AssertDuplicateOf(kernel, Standalone("MA2600060 "), "MA2600060 ", "SC-1");

        ReplayAssert.RebuildsIdenticalState(kernel);
        var replayed = kernel.Replay();
        AssertDuplicateOf(replayed, Standalone("MA2600060"), "MA2600060", "SC-1");
        AssertDuplicateOf(replayed, Issued("ma2600060"), "ma2600060", "SC-1");
        Assert.Equal("MA2600060", MemoState(replayed, "SC-1").CreditMemo.IssuedNo);
    }

    // --- IN-SCM11 records, lists, search ------------------------------------------------------------------------------

    [Fact]
    public async Task IN_SCM11_the_record_and_the_list_show_a_standalone_credit_memos_issued_number_and_search_finds_it()
    {
        // [SCENARIO] IN-SCM11.
        var kernel = Kernel(Standalone("MA2600060"), Issued("MA2600040"), Standalone(null));

        var sc1 = await RecordAsync(kernel, "SC-1");
        var sc2 = await RecordAsync(kernel, "SC-2");
        Assert.Equal(("MA2600060", (string?)null, Original, (RecordRef?)null), (sc1.IssuedNo, sc1.InvoiceIssuedNo, sc1.OriginalInvoiceNo, sc1.Invoice));
        Assert.Null(sc2.IssuedNo);

        var rows = ListReads.All<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, ListReads.Request(50));
        Assert.Equal(
            [("SC-1", "MA2600060"), ("SC-2", null)],
            rows.OrderBy(r => r.Number, StringComparer.Ordinal).Select(r => (r.Number, r.IssuedNo)).ToArray());

        string[] Found(string q) => [.. ListReads.All<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, ListReads.Request(50, q: q)).Select(r => r.Number).Order(StringComparer.Ordinal)];
        Assert.Equal(["SC-1"], Found("MA2600060"));
        Assert.Equal(["SC-1"], Found("ma26000"));
    }

    // --- IN-SCM20 the next step: credit it first, only when an invoice holds the number ---------------------------------

    [Fact]
    public void IN_SCM20_the_duplicate_suggests_crediting_only_when_an_invoice_holds_the_number()
    {
        // [SCENARIO] IN-SCM20: SI-1 MA2600040 (open); standalone SC-1 MA2600060; SC-2 credits SI-2 with MA2600050.
        var kernel = Kernel(Issued("MA2600040"), Standalone("MA2600060"), Issued(null), Credit("SI-2", "MA2600050"));

        var byInvoice = Refused(kernel, Standalone("MA2600040"), SalesErrors.IssuedNoDuplicate);
        AssertArgs(byInvoice, ("no", "SI-1"));
        Assert.Equal("sales.post-credit-memo", byInvoice.Suggestion?.Command);

        var byStandalone = Refused(kernel, Issued("MA2600060"), SalesErrors.IssuedNoDuplicate);
        AssertArgs(byStandalone, ("no", "SC-1"));
        Assert.Null(byStandalone.Suggestion);

        var byCreditMemo = Refused(kernel, Issued("MA2600050"), SalesErrors.IssuedNoDuplicate);
        AssertArgs(byCreditMemo, ("no", "SC-2"));
        Assert.Null(byCreditMemo.Suggestion);
    }

    // --- IN-SCM18 the designed form, IN-SCM19 events stored before the change ---------------------------------------------

    [Fact]
    public void IN_SCM18_the_designed_form_does_not_offer_the_issued_number()
    {
        // [SCENARIO] IN-SCM18 (as IN19): for migration and import; the generated command form and MCP carry it.
        var views = Kernel().Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

        var fields = views["sales.standalone-credit-memo"].GetProperty("sections").EnumerateArray()
            .SelectMany(s => s.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()));

        Assert.DoesNotContain("issuedNo", fields);
    }

    [Fact]
    public void IN_SCM19_a_reversal_event_stored_without_an_issued_number_reads_with_null()
    {
        // [SCENARIO] IN-SCM19: the member is optional in the same contract (party-snapshot decision 5).
        var kernel = Kernel(Standalone(null));
        var reversal = Assert.Single(Run(kernel, TestContexts.Default, Reverse("SC-1", Nov25)).Events, e => ContractNameAttribute.Of(e.Event.GetType()) == Reversed).Event;
        var stored = JsonNode.Parse(JsonSerializer.Serialize(reversal, reversal.GetType(), KernelJson.Options))!.AsObject();
        stored.Remove("issuedNo");

        var read = (Event)JsonSerializer.Deserialize(stored.ToJsonString(), reversal.GetType(), KernelJson.Options)!;

        var json = JsonNode.Parse(Json(read))!.AsObject();
        Assert.True(json.ContainsKey("issuedNo"), "sales.credit-memo-reversed must have the issuedNo member (decision S4).");
        Assert.Null(json["issuedNo"]);
        Assert.Equal(Json(reversal), Json(read));
    }
}
