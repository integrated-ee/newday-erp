using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md SCM40–SCM44 and SCM71–SCM72 (#405): <c>sales.post-standalone-credit-memo</c>
/// credits an invoice of the company's old system with its own lines and tax, as the negative of the invoice those lines
/// would make, naming the original invoice as text; <c>sales.reverse-credit-memo</c> is its compensating command.
/// </summary>
public sealed class StandaloneSalesCreditMemoTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);
    private static readonly DateOnly Nov25 = new(2026, 11, 25);
    private static readonly DateOnly OriginalDate = new(2025, 10, 15);
    private const string Original = "2025-0142";
    private const string Reversed = "sales.credit-memo-reversed";

    private static PostStandaloneSalesCreditMemo Scm40(Guid? commandId = null, string? currency = null) =>
        new(commandId ?? Id(), CustomerC, Nov20, Original, [Line(1m, 100.00m)], OriginalInvoiceDate: OriginalDate, Currency: currency);

    private static ReverseSalesCreditMemo Reverse(string creditMemoNo, DateOnly postingDate, Guid? commandId = null) => new(commandId ?? Id(), creditMemoNo, postingDate);

    private static SalesCreditMemoPosted Scm40Posted() => new(
        "SC-1",
        null!, // no invoice in New Day (spec open question 2: the event's invoiceNo becomes nullable)
        CustomerC,
        CustomerName,
        Nov20,
        Nov20,
        Nov20,
        Eur,
        1m,
        100.00m,
        24.00m,
        124.00m,
        124.00m,
        EstonianAccounts.Receivables,
        [new PostedSalesLine(1, "Consulting", 1m, 100.00m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, 24m, 24.00m, Nov20, EstonianAccounts.Revenue, Dimensions.None)],
        [new PostedTaxLine(2, EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, StandardRateFrom, Nov20, 100.00m, 24.00m, 100.00m, 24.00m, EstonianAccounts.VatPayable)],
        PartySnapshotTests.C1, // the customer's current version: there is no invoice snapshot to copy
        PostingGroup: EstonianPostingGroups.Domestic,
        OriginalInvoiceNo: Original,
        OriginalInvoiceDate: OriginalDate);

    private static decimal Balance(InMemoryKernel kernel) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == EstonianAccounts.Receivables && l.Party == SalesStreams.Party(CustomerC)).Sum(l => l.Amount.Amount);

    private static SalesCreditMemoPosted Posted(ScenarioResult result) =>
        Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>());

    [Fact]
    public void SCM40_a_credit_memo_for_an_old_invoice_posts_SC_1_with_its_own_lines_negated()
    {
        // [SCENARIO] SCM40: receivables credited (C is owed 124.00), revenue and VAT payable debited; no invoice touched.
        var result = WithCustomer()
            .When(Scm40())
            .ThenEventsIn(SalesStreams.CreditMemo(Company, "SC-1"), Scm40Posted())
            .ThenNumbers("SC-1")
            .ThenLines(
                (EstonianAccounts.Receivables, -124.00m),
                (EstonianAccounts.Revenue, 100.00m),
                (EstonianAccounts.VatPayable, 24.00m))
            .ThenState(SalesStreams.CreditMemo(Company, "SC-1"), new SalesCreditMemoState(Scm40Posted()))
            .ThenLedgerBalances();

        Assert.DoesNotContain(result.Executed.Events, e => e.Event is SalesInvoiceCredited);
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("SC-1", Nov20), (entry.DocumentNo, entry.PostingDate));
        Assert.Equal(SalesStreams.Party(CustomerC), entry.Lines[0].Party);
        Assert.DoesNotContain(entry.Lines, l => l.Description is not null && l.Description.Contains(Original, StringComparison.Ordinal));
        Assert.Equal(-124.00m, Balance(result.Kernel));
        Assert.Equal("SC-1", Assert.Single(result.Simulated.Numbers).Value);
    }

    [Fact]
    public void SCM41_in_USD_it_posts_at_the_rate_of_its_posting_date_keeping_the_source_amounts()
    {
        var result = WithCustomer()
            .GivenExecuted(CreateUsd(), UsdRate(new DateOnly(2026, 11, 1), 0.92m))
            .When(Scm40(currency: Usd))
            .ThenLines(
                (EstonianAccounts.Receivables, -114.08m),
                (EstonianAccounts.Revenue, 92.00m),
                (EstonianAccounts.VatPayable, 22.08m))
            .ThenLedgerBalances();

        Assert.Equal(new decimal?[] { -124.00m, 100.00m, 24.00m }, Assert.Single(result.Executed.JournalEntries).Lines.Select(l => l.SourceAmount?.Amount).ToArray());
        var posted = Posted(result);
        Assert.Equal((Usd, 0.92m, 124.00m, 114.08m), (posted.Currency, posted.ExchangeRate, posted.Total, posted.TotalAccounting));
    }

    [Fact]
    public void SCM42_a_credit_memo_without_lines_is_refused() =>
        WithCustomer().When(Scm40() with { Lines = [] }).ThenRefused("credit-memo.no-lines", "lines");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void SCM42_the_original_invoice_number_is_required(string number) =>
        WithCustomer().When(Scm40() with { OriginalInvoiceNo = number }).ThenRefused("credit-memo.original-invoice-no-required", "originalInvoiceNo");

    [Fact]
    public void SCM42_an_original_invoice_number_over_50_characters_is_refused() =>
        WithCustomer().When(Scm40() with { OriginalInvoiceNo = new string('9', 51) }).ThenRefused("credit-memo.original-invoice-no-too-long", "originalInvoiceNo");

    [Fact]
    public void SCM42_an_original_invoice_dated_after_the_credit_memo_is_refused() =>
        WithCustomer().When(Scm40() with { OriginalInvoiceDate = new DateOnly(2026, 11, 21) }).ThenRefused("credit-memo.original-invoice-after-credit-memo", "originalInvoiceDate");

    [Fact]
    public void SCM42_a_reason_of_251_characters_is_refused_and_250_posts()
    {
        WithCustomer().When(Scm40() with { Reason = new string('r', 251) }).ThenRefused(SalesErrors.CreditMemoReasonTooLong, "reason");
        var posted = Posted(WithCustomer().When(Scm40() with { Reason = "  " + new string('r', 250) + " " }));
        Assert.Equal(new string('r', 250), posted.Reason);
    }

    [Fact]
    public void SCM42_line_errors_are_reported_together_under_the_credit_memos_codes()
    {
        var command = Scm40() with { Lines = [Line(1m, 10.00m, description: ""), Line(0m, 10.00m), Line(1m, -0.01m)] };

        var result = WithCustomer().When(command).ThenRefused("credit-memo.description-required", "lines[0].description");

        Assert.Contains(result.Executed.Errors, e => e is { Code: "credit-memo.quantity-invalid", Field: "lines[1].quantity" });
        Assert.Contains(result.Executed.Errors, e => e is { Code: "credit-memo.unit-price-invalid", Field: "lines[2].unitPrice" });
        Assert.Equal(0L, result.Kernel.LastSequence(Company, SalesNumberSeries.CreditMemo));
    }

    [Fact]
    public void SCM42_a_credit_memo_whose_lines_are_all_zero_is_refused() =>
        WithCustomer().When(Scm40() with { Lines = [Line(1m, 0m)] }).ThenRefused("credit-memo.nothing-to-post", "lines");

    [Fact]
    public void SCM42_an_unknown_customer_is_refused() =>
        WithCustomer().When(Scm40() with { CustomerId = Guid.NewGuid() }).ThenRefused(SalesErrors.CustomerNotFound, "customerId");

    [Fact]
    public void SCM42_an_unknown_product_group_is_refused_on_the_line() =>
        WithCustomer().When(Scm40() with { Lines = [new SalesLine("X", 1m, 10.00m, "NOPE")] }).ThenRefused(FinanceErrors.PostingGroupNotFound, "lines[0].productGroup");

    [Fact]
    public void SCM42_a_closed_period_refuses_it_and_draws_no_number()
    {
        var result = WithCustomer().GivenExecuted(new ClosePeriod(Id(), new DateOnly(2026, 11, 1))).When(Scm40()).ThenRefused(PeriodErrorCodes.Closed);

        Assert.Equal(0L, result.Kernel.LastSequence(Company, SalesNumberSeries.CreditMemo));
    }

    [Fact]
    public void SCM43_a_retry_with_the_same_command_id_is_a_duplicate()
    {
        var command = Scm40();
        var kernel = NewKernel(null, NewCustomer(), command);

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(again.Duplicate, "The retry must be a duplicate, got " + Json(again.Errors));
        Assert.Single(kernel.Journal, e => e.Entry.DocumentNo == "SC-1");
        Assert.Equal(1L, kernel.LastSequence(Company, SalesNumberSeries.CreditMemo));
    }

    // --- SCM44: reversal ---------------------------------------------------------------------------------

    [Fact]
    public void SCM44_reversing_SC_1_posts_its_entry_negated_under_the_same_number_and_clears_the_customer()
    {
        var result = WithCustomer()
            .GivenExecuted(Scm40())
            .When(Reverse("SC-1", Nov25))
            .ThenNumbers()
            .ThenLines(
                (EstonianAccounts.Receivables, 124.00m),
                (EstonianAccounts.Revenue, -100.00m),
                (EstonianAccounts.VatPayable, -24.00m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("SC-1", Nov25), (entry.DocumentNo, entry.PostingDate));
        Assert.Equal(0m, Balance(result.Kernel));
        var reversed = Assert.Single(result.Executed.Events, e => ContractNameAttribute.Of(e.Event.GetType()) == Reversed);
        Assert.Equal(SalesStreams.CreditMemo(Company, "SC-1"), reversed.Stream);
        var json = JsonNode.Parse(Json(reversed.Event))!;
        Assert.Equal(("SC-1", "2026-11-25"), ((string?)json["no"], (string?)json["vatDate"]));
    }

    [Fact]
    public void SCM44_a_credit_memo_can_be_reversed_once() =>
        WithCustomer().GivenExecuted(Scm40(), Reverse("SC-1", Nov25)).When(Reverse("SC-1", Nov25)).ThenRefused("credit-memo.already-reversed", "creditMemoNo");

    [Fact]
    public void SCM44_an_unknown_credit_memo_is_refused() =>
        WithCustomer().GivenExecuted(Scm40()).When(Reverse("SC-9", Nov25)).ThenRefused("credit-memo.not-found", "creditMemoNo");

    [Fact]
    public void SCM44_a_credit_memo_of_an_invoice_is_refused_suggesting_posting_the_invoice_again()
    {
        var result = WithCustomer()
            .GivenExecuted(V1Invoice(), CreditMemo("SI-1", Nov20))
            .When(Reverse("SC-1", Nov25))
            .ThenRefused("credit-memo.credits-an-invoice", "creditMemoNo");

        Assert.Equal("sales.post-invoice", Error(result, "credit-memo.credits-an-invoice").Suggestion?.Command);
    }

    [Fact]
    public void SCM44_a_reversal_dated_before_the_credit_memo_is_refused() =>
        WithCustomer().GivenExecuted(Scm40()).When(Reverse("SC-1", new DateOnly(2026, 11, 19))).ThenRefused("credit-memo.reverse-before-credit-memo", "postingDate");

    // --- surface ----------------------------------------------------------------------------------------

    [Fact]
    public void SCM60_the_sales_module_handles_the_two_new_commands()
    {
        var commands = ModuleCatalog.Build(AllModules()).Commands;

        Assert.Equal("sales.post-standalone-credit-memo", commands.GetValueOrDefault(typeof(PostStandaloneSalesCreditMemo)));
        Assert.Equal("sales.reverse-credit-memo", commands.GetValueOrDefault(typeof(ReverseSalesCreditMemo)));
    }

    [Fact]
    public void SCM71_SCM72_the_module_ships_the_form_the_list_create_and_the_record_actions()
    {
        var catalog = ModuleCatalog.Build(AllModules());
        var views = catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

        Assert.True(views.ContainsKey("sales.standalone-credit-memo"), "The view sales.standalone-credit-memo must be registered.");
        var view = views["sales.standalone-credit-memo"];
        Assert.Equal(("form", "sales.post-standalone-credit-memo", "journal-lines"), (view.GetProperty("kind").GetString(), view.GetProperty("command").GetString(), view.GetProperty("preview").GetString()));
        Assert.Equal(("Credit memo with lines", "Kreeditarve ridadega"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        var fields = view.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("fields").EnumerateArray()).Select(f => f.GetProperty("field").GetString()).ToArray();
        Assert.Equal(new[] { "customerId", "originalInvoiceNo", "originalInvoiceDate", "currency", "documentDate", "postingDate", "reason", "lines" }, fields);
        Assert.Equal("sales.standalone-credit-memo", views[SalesReadNames.CreditMemoList].GetProperty("create").GetProperty("view").GetString());

        var customer = Assert.Single(catalog.RecordReads, r => r.Entity == SalesReadNames.Customer);
        Assert.Equal("$self", Assert.Single(customer.Actions, a => a.Command == "sales.post-standalone-credit-memo").Prefill["customerId"]);
        var memo = Assert.Single(catalog.RecordReads, r => r.Entity == SalesReadNames.CreditMemo);
        var reverse = Assert.Single(memo.Actions, a => a.Command == "sales.reverse-credit-memo");
        Assert.Equal(("$self", "$today"), (reverse.Prefill["creditMemoNo"], reverse.Prefill["postingDate"]));
        Assert.True(reverse.WhenField is not null || reverse.UnlessField is not null, "Reverse must be offered only on a standalone credit memo that is not reversed.");
    }
}
