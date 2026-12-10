using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;
using static NewDay.Modules.Purchasing.Tests.StandaloneCreditMemoData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md SCM1–SCM15 (#405): <c>purchase.post-standalone-credit-memo</c> posts a vendor's
/// credit note whose invoice is not in New Day with its own lines and tax, as the negative of the invoice those lines
/// would make, in its own VAT period, without touching any invoice.
/// </summary>
public sealed class StandaloneCreditMemoTests
{
    /// <summary>SCM1's event: positive amounts as on the vendor's credit note, no invoice, the original invoice as text.</summary>
    internal static PurchaseCreditMemoPosted Scm1Posted() => new(
        "PC-1",
        null!, // no invoice in New Day (spec open question 2: the event's invoiceNo becomes nullable)
        VendorV,
        VendorVName,
        "KR-77",
        Nov20,
        Nov20,
        Nov20,
        Eur,
        1m,
        240.00m,
        57.60m,
        297.60m,
        297.60m,
        EstonianAccounts.Payables,
        [
            new PostedPurchaseLine(1, "Paper", 2m, 100.00m, 200.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard, 24m, 48.00m, 0m, Nov20, Dimensions.None),
            new PostedPurchaseLine(2, "Courier", 1m, 40.00m, 40.00m, OtherExpenses, EstonianTaxCategories.Standard, 24m, 9.60m, 0m, Nov20, Dimensions.None),
        ],
        [new PostedPurchaseTaxLine(3, null, EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, StandardRateFrom, Nov20, 240.00m, 57.60m, 240.00m, 57.60m, EstonianAccounts.VatDeductible, null)],
        PurchasePartySnapshotTests.V1, // the vendor's current version: there is no invoice snapshot to copy
        PostingGroup: EstonianPostingGroups.Domestic,
        OriginalInvoiceNo: "A-0999",
        OriginalInvoiceDate: Oct15);

    // --- SCM1–SCM3 ---------------------------------------------------------------------------------

    [Fact]
    public void SCM1_V_credit_note_KR_77_posts_PC_1_with_its_own_lines_negated_and_no_invoice()
    {
        // [SCENARIO] SCM1: payables debited (V now owes 297.60), expenses and input VAT credited; the event is the existing
        // purchase.credit-memo-posted with no invoice and the original invoice as text.
        var result = WithVendor()
            .When(Scm1())
            .ThenEventsIn(PurchaseStreams.CreditMemo(Company, "PC-1"), Scm1Posted())
            .ThenNumbers("PC-1")
            .ThenLines(
                (EstonianAccounts.Payables, 297.60m),
                (EstonianAccounts.Purchases, -200.00m),
                (OtherExpenses, -40.00m),
                (EstonianAccounts.VatDeductible, -57.60m))
            .ThenState(PurchaseStreams.CreditMemo(Company, "PC-1"), new PurchaseCreditMemoState(Scm1Posted()))
            .ThenLedgerBalances();

        Assert.DoesNotContain(result.Executed.Events, e => e.Event is PurchaseInvoiceCredited);
        Assert.Single(result.Executed.Events); // nothing but the credit memo
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("PC-1", Nov20), (entry.DocumentNo, entry.PostingDate));
        Assert.Equal(PurchaseStreams.Party(VendorV), entry.Lines[0].Party);
        Assert.All(entry.Lines.Skip(1), l => Assert.Null(l.Party));
        Assert.Equal(297.60m, Balance(result.Kernel, EstonianAccounts.Payables, VendorV));
    }

    [Fact]
    public void SCM2_line_texts_name_the_number_and_never_the_vendors_numbers()
    {
        // [SCENARIO] SCM2 (ADR 0002 item 9, ADR 0024 consequence 1).
        var result = WithVendor().When(Scm1());

        var texts = Assert.Single(result.Executed.JournalEntries).Lines.Select(l => l.Description).ToArray();
        Assert.Equal(new[] { "PC-1", "PC-1 " + PurchasesName, "PC-1 " + OtherExpensesName, "PC-1 Standardmäär 24%" }, texts);
        Assert.DoesNotContain(texts, t => t is not null && (t.Contains("KR-77", StringComparison.Ordinal) || t.Contains("A-0999", StringComparison.Ordinal)));
    }

    [Fact]
    public void SCM3_simulating_previews_PC_1_and_writes_nothing()
    {
        // [SCENARIO] SCM3: the scenario DSL simulates first and fails if anything changed; the simulation shows the same
        // events and the number preview, and the real posting still gets PC-1.
        var result = WithVendor().When(Scm1()).ThenNumbers("PC-1");

        Assert.Equal("PC-1", Assert.Single(result.Simulated.Numbers).Value);
        Assert.Equal(Json(Scm1Posted()), Json(Assert.Single(result.Simulated.Events).Event));
        Assert.Equal(1L, result.Kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo));
    }

    // --- SCM4–SCM8: reverse charge, currency, defaults, rates, dates -------------------------------------

    [Fact]
    public void SCM4_a_reverse_charged_credit_note_reduces_input_VAT_and_self_assessed_VAT_by_the_same_amount()
    {
        // [SCENARIO] SCM4.
        var result = WithVendors()
            .When(Scm4())
            .ThenLines(
                (EstonianAccounts.Payables, 200.00m),
                (OtherExpenses, -200.00m),
                (EstonianAccounts.VatDeductible, -48.00m),
                (EstonianAccounts.ReverseChargeVatPayable, 48.00m))
            .ThenLedgerBalances();

        var posted = PostedCreditMemo(result);
        Assert.Equal((0.00m, 200.00m, 200.00m), (posted.Tax, posted.Net, posted.Total));
        var tax = Assert.Single(posted.TaxLines);
        Assert.Equal((2, 3), (tax.DeductibleEntryLine, tax.ReverseChargeEntryLine));
        Assert.Equal((TaxTreatment.ReverseCharge, 48.00m, 48.00m), (tax.Treatment, tax.Amount, tax.AmountAccounting));
        Assert.Equal((EstonianAccounts.VatDeductible, EstonianAccounts.ReverseChargeVatPayable), (tax.DeductibleAccount, tax.ReverseChargeAccount));
        var line = Assert.Single(posted.Lines);
        Assert.Equal((0m, 48.00m), (line.ChargedTax, line.SelfAssessedTax));
        Assert.Equal(200.00m, Balance(result.Kernel, EstonianAccounts.Payables, VendorW));
    }

    [Fact]
    public void SCM5_A_US_vendors_credit_note_of_216_20_USD_at_0_8650_posts_187_01_and_reverses_44_88_of_self_assessed_and_input_VAT()
    {
        // [SCENARIO] SCM5, a US vendor's credit note: ABCD1234-0005-CN-01 of 21 Nov for an API invoice settled before the migration.
        // 216.20 × 0.8650 = 187.013 → 187.01; 24 % of 216.20 USD = 51.888 → 51.89 USD → 44.88 EUR (also 24 % of 187.01).
        var result = WithAll()
            .When(Scm5())
            .ThenNumbers("PC-1")
            .ThenLines(
                (EstonianAccounts.Payables, 187.01m),
                (OtherExpenses, -187.01m),
                (EstonianAccounts.VatDeductible, -44.88m),
                (EstonianAccounts.ReverseChargeVatPayable, 44.88m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(new decimal?[] { 216.20m, -216.20m, -51.89m, 51.89m }, entry.Lines.Select(l => l.SourceAmount?.Amount).ToArray());
        Assert.All(entry.Lines, l => Assert.Equal(Usd, l.SourceAmount!.Value.Currency.Code));
        Assert.Equal(PurchaseStreams.Party(VendorA), entry.Lines[0].Party);

        var posted = PostedCreditMemo(result);
        Assert.Null(posted.InvoiceNo);
        Assert.Equal(("ABCD1234-0005-CN-01", "ABCD1234-0005", (DateOnly?)null), (posted.VendorCreditMemoNo, posted.OriginalInvoiceNo, posted.OriginalInvoiceDate));
        Assert.Equal((Usd, UsdRate0865), (posted.Currency, posted.ExchangeRate));
        Assert.Equal((216.20m, 0.00m, 216.20m, 187.01m), (posted.Net, posted.Tax, posted.Total, posted.TotalAccounting));
        Assert.Equal((Nov21, Nov21), (posted.DocumentDate, posted.VatDate));
        Assert.Equal(EstonianPostingGroups.Foreign, posted.PostingGroup);
        var tax = Assert.Single(posted.TaxLines);
        Assert.Equal((TaxTreatment.ReverseCharge, 24m, Nov21), (tax.Treatment, tax.Rate, tax.TaxDate));
        Assert.Equal((216.20m, 51.89m, 187.01m, 44.88m), (tax.Base, tax.Amount, tax.BaseAccounting, tax.AmountAccounting));
        Assert.Equal(187.01m, Balance(result.Kernel, EstonianAccounts.Payables, VendorA));
        Assert.Equal(216.20m, SourceBalance(result.Kernel, EstonianAccounts.Payables, VendorA, Usd));
    }

    [Fact]
    public void SCM6_a_line_without_a_category_defaults_like_an_invoice_line_for_a_non_EU_vendor()
    {
        // [SCENARIO] SCM6 (vat-from-item T19 on the credit memo): SERVICES for a non-eu vendor is RC-PURCHASE.
        var defaulted = Scm5() with { Lines = [new PurchaseLine("Cloud API", 1m, 216.20m, OtherExpenses, null, null, EstonianPostingGroups.Services)] };

        var result = WithAll()
            .When(defaulted)
            .ThenLines(
                (EstonianAccounts.Payables, 187.01m),
                (OtherExpenses, -187.01m),
                (EstonianAccounts.VatDeductible, -44.88m),
                (EstonianAccounts.ReverseChargeVatPayable, 44.88m));

        var line = Assert.Single(PostedCreditMemo(result).Lines);
        Assert.Equal(EstonianTaxCategories.ReverseChargePurchase, line.TaxCategory);
        Assert.Equal(new TaxCategoryDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PartyVatTreatment.NonEu), line.TaxDefault);
    }

    [Fact]
    public void SCM7_the_original_invoice_date_decides_the_rate_that_was_charged()
    {
        // [SCENARIO] SCM7: STANDARD becomes 25 % from 15 Nov. The credit note of an invoice of 3 Nov credits 24 %; one
        // without the original date takes the rate an invoice of its own dates would (25 %). Its tax date is its own.
        var rise = new SetTaxRate(Id(), EstonianTaxCategories.Standard, new DateOnly(2026, 11, 15), 25m);
        var withOriginal = Standalone(VendorV, "KR-24", Nov20, Line(1m, 100.00m)) with { OriginalInvoiceDate = Nov3 };
        var without = Standalone(VendorV, "KR-25", Nov20, Line(1m, 100.00m));

        var charged = WithVendor().GivenExecuted(rise).When(withOriginal)
            .ThenLines((EstonianAccounts.Payables, 124.00m), (EstonianAccounts.Purchases, -100.00m), (EstonianAccounts.VatDeductible, -24.00m));
        var current = WithVendor().GivenExecuted(rise).When(without)
            .ThenLines((EstonianAccounts.Payables, 125.00m), (EstonianAccounts.Purchases, -100.00m), (EstonianAccounts.VatDeductible, -25.00m));

        var a = Assert.Single(PostedCreditMemo(charged).TaxLines);
        var b = Assert.Single(PostedCreditMemo(current).TaxLines);
        Assert.Equal((24m, (DateOnly?)StandardRateFrom, Nov20), (a.Rate, a.RateValidFrom, a.TaxDate));
        Assert.Equal((25m, (DateOnly?)new DateOnly(2026, 11, 15), Nov20), (b.Rate, b.RateValidFrom, b.TaxDate));
    }

    [Fact]
    public void SCM8_the_credit_notes_own_date_is_its_VAT_date_even_when_it_posts_later()
    {
        // [SCENARIO] SCM8: dated 21 Nov, posted 30 Nov: the VAT line names tax date 21 Nov.
        var command = Scm1() with { DocumentDate = Nov21, PostingDate = Nov30 };

        var result = WithVendor().When(command);

        var posted = PostedCreditMemo(result);
        Assert.Equal((Nov30, Nov21, Nov21), (posted.PostingDate, posted.DocumentDate, posted.VatDate));
        Assert.Equal(Nov21, Assert.Single(posted.TaxLines).TaxDate);
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(Nov30, entry.PostingDate);
        Assert.Equal(Nov21, entry.Lines[3].TaxDate);
    }

    // --- SCM9, SCM10: refusals ------------------------------------------------------------------------------

    [Fact]
    public void SCM9_a_credit_note_without_lines_is_refused() =>
        WithVendor().When(Scm1() with { Lines = [] }).ThenRefused("purchase-credit-memo.no-lines", "lines");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SCM9_the_vendors_credit_memo_number_is_required(string number) =>
        WithVendor().When(Scm1(vendorCreditMemoNo: number)).ThenRefused("purchase-credit-memo.vendor-credit-memo-no-required", "vendorCreditMemoNo");

    [Fact]
    public void SCM9_a_vendor_credit_memo_number_over_50_characters_is_refused_and_50_post()
    {
        WithVendor().When(Scm1(vendorCreditMemoNo: new string('K', 51))).ThenRefused("purchase-credit-memo.vendor-credit-memo-no-too-long", "vendorCreditMemoNo");
        WithVendor().When(Scm1(vendorCreditMemoNo: "  " + new string('Ä', 50) + "  ")).ThenNumbers("PC-1");
    }

    [Fact]
    public void SCM9_an_original_invoice_number_over_50_characters_is_refused() =>
        WithVendor().When(Scm1() with { OriginalInvoiceNo = new string('A', 51) }).ThenRefused("purchase-credit-memo.original-invoice-no-too-long", "originalInvoiceNo");

    [Fact]
    public void SCM9_an_original_invoice_dated_after_the_credit_note_is_refused() =>
        WithVendor().When(Scm1() with { OriginalInvoiceDate = Nov21 }).ThenRefused("purchase-credit-memo.original-invoice-after-credit-memo", "originalInvoiceDate");

    [Fact]
    public void SCM9_line_errors_are_reported_together_under_the_credit_memos_codes()
    {
        // [SCENARIO] SCM9: every line error on its own field at once; no number drawn.
        var command = Scm1() with
        {
            Lines =
            [
                Line(1m, 10.00m, description: " "),
                Line(0m, 10.00m),
                Line(1.0000001m, 10.00m),
                Line(1m, -1.00m),
            ],
        };

        var result = WithVendor().When(command).ThenRefused("purchase-credit-memo.description-required", "lines[0].description");

        Assert.Contains(result.Executed.Errors, e => e is { Code: "purchase-credit-memo.quantity-invalid", Field: "lines[1].quantity" });
        Assert.Contains(result.Executed.Errors, e => e is { Code: "purchase-credit-memo.quantity-invalid", Field: "lines[2].quantity" });
        Assert.Contains(result.Executed.Errors, e => e is { Code: "purchase-credit-memo.unit-price-invalid", Field: "lines[3].unitPrice" });
        Assert.Equal(0L, result.Kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo));
    }

    [Fact]
    public void SCM9_a_credit_note_whose_lines_are_all_zero_is_refused() =>
        WithVendor().When(Scm1() with { Lines = [Line(1m, 0m), Line(2m, 0m)] }).ThenRefused("purchase-credit-memo.nothing-to-post", "lines");

    [Fact]
    public void SCM10_an_unknown_vendor_is_refused_suggesting_vendor_create()
    {
        var result = WithVendor().When(Scm1() with { VendorId = Guid.NewGuid() }).ThenRefused(PurchaseErrors.VendorNotFound, "vendorId");

        Assert.Equal("vendor.create", Error(result, PurchaseErrors.VendorNotFound).Suggestion?.Command);
    }

    [Theory]
    [InlineData("9999", "account.not-found")]
    [InlineData(EstonianAccounts.Payables, "account.no-direct-posting")]
    public void SCM10_a_line_must_post_to_an_account_a_line_may_post_to(string account, string code) =>
        WithVendor().When(Scm1() with { Lines = [Line(1m, 10.00m, account: account)] }).ThenRefused(code, "lines[0].account");

    [Fact]
    public void SCM10_an_unknown_tax_category_is_refused() =>
        WithVendor().When(Scm1() with { Lines = [Line(1m, 10.00m, taxCategory: "NOPE")] }).ThenRefused("tax.category-not-found", "lines[0].taxCategory");

    [Fact]
    public void SCM10_an_unknown_currency_is_refused() =>
        WithVendor().When(Scm1() with { Currency = "XYZ" }).ThenRefused("currency.not-found", "currency");

    [Fact]
    public void SCM10_a_closed_period_refuses_it_and_draws_no_number()
    {
        var result = WithVendor()
            .GivenExecuted(new ClosePeriod(Id(), new DateOnly(2026, 11, 1)))
            .When(Scm1())
            .ThenRefused(PeriodErrorCodes.Closed);

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo));
        Assert.Null(result.Kernel.State<PurchaseCreditMemoState>(PurchaseStreams.CreditMemo(Company, "PC-1")));
    }

    // --- SCM11, SCM12: vendor credit memo numbers and retries -----------------------------------------

    [Fact]
    public void SCM11_a_vendor_credit_memo_number_used_on_a_credit_memo_of_an_invoice_is_refused_on_a_standalone_one() =>
        WithVendor()
            .GivenExecuted(P21Invoice(), CreditMemo("PI-1", Nov20, "KR-5"))
            .When(Standalone(VendorV, " kr-5", Nov20, Line(1m, 10.00m)))
            .ThenRefused(PurchaseErrors.CreditMemoDuplicateVendorCreditMemo, "vendorCreditMemoNo");

    [Fact]
    public void SCM11_a_vendor_credit_memo_number_used_on_a_standalone_one_is_refused_on_a_credit_memo_of_an_invoice() =>
        WithVendor()
            .GivenExecuted(P21Invoice(), Scm1())
            .When(CreditMemo("PI-1", Nov20, "KR-77"))
            .ThenRefused(PurchaseErrors.CreditMemoDuplicateVendorCreditMemo, "vendorCreditMemoNo");

    [Fact]
    public void SCM11_two_standalone_credit_notes_of_one_vendor_with_one_number_are_refused_but_another_vendor_may_use_it()
    {
        WithVendors().GivenExecuted(Scm1()).When(Scm1()).ThenRefused(PurchaseErrors.CreditMemoDuplicateVendorCreditMemo, "vendorCreditMemoNo");
        WithVendors().GivenExecuted(Scm1()).When(Standalone(VendorW, "KR-77", Nov20, Line(1m, 10.00m, taxCategory: EstonianTaxCategories.ReverseChargePurchase))).ThenNumbers("PC-2");
    }

    [Fact]
    public void SCM12_a_retry_with_the_same_command_id_is_a_duplicate_and_posts_nothing_more()
    {
        // [SCENARIO] SCM12: the duplicate number check never refuses the retry of the command that set the number.
        var command = Scm1();
        var kernel = NewKernel(null, NewVendor(), command);

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(again.Duplicate, "The retry must be recognised as a duplicate, got " + Json(again.Errors));
        Assert.Single(EntriesOf(kernel, "PC-1"));
        Assert.Equal(1L, kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo));
        Assert.Equal(Json(Scm1Posted()), Json(Assert.Single(again.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>())));

        var newId = kernel.Execute(TestContexts.Default, CommandPlan.Of(command with { CommandId = Id() }));
        Assert.Contains(newId.Errors, e => e.Code == PurchaseErrors.CreditMemoDuplicateVendorCreditMemo);
    }

    // --- SCM13: explain ---------------------------------------------------------------------------------

    [Fact]
    public async Task SCM13_the_vendors_balance_explains_to_the_standalone_credit_memo_and_its_command()
    {
        var kernel = NewKernel(null, NewVendor());
        var command = Scm1();
        Run(kernel, TestContexts.AgentForUser, command);

        var balance = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget(EstonianAccounts.Payables, PurchaseStreams.Party(VendorV))), Ct);

        Assert.NotNull(balance);
        Assert.Equal(297.60m, balance.Amount);
        var pc1 = Assert.Single(balance.Entries);
        Assert.Equal(("PC-1", 297.60m), (pc1.DocumentNo, pc1.Amount));
        Assert.Equal((command.CommandId, "purchase.post-standalone-credit-memo"), (pc1.Command.CommandId, pc1.Command.CommandName));
        Assert.Equal(TestContexts.AgentForUser.Actor, pc1.Command.Actor);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, pc1.Command.OnBehalfOf);
    }

    [Fact]
    public async Task SCM13_the_input_VAT_line_explains_to_its_category_rate_date_and_base()
    {
        var kernel = NewKernel(null, NewVendor(), Scm1());
        var explained = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(Entry(kernel, "PC-1").Sequence, 3)), Ct);

        Assert.NotNull(explained);
        var line = Assert.Single(Assert.Single(explained.Entries).Lines);
        Assert.Equal(EstonianAccounts.VatDeductible, line.Line.Account);
        string Fact(string code) => Assert.Single(line.Facts, f => f.Code == code).Value;
        Assert.Equal(EstonianTaxCategories.Standard, Fact(PurchaseTaxLineFacts.Category));
        Assert.Equal("normal", Fact(PurchaseTaxLineFacts.Treatment));
        Assert.Equal("24", Fact(PurchaseTaxLineFacts.Rate));
        Assert.Equal("2026-11-20", Fact(PurchaseTaxLineFacts.TaxDate));
        Assert.Equal("240.00", Fact(PurchaseTaxLineFacts.Base));
        Assert.Equal(PurchaseStreams.CreditMemo(Company, "PC-1"), Assert.Single(line.Facts, f => f.Code == PurchaseTaxLineFacts.Base).Source);
    }

    // --- SCM14, SCM15: records, lists, an original number that is in New Day ----------------------------

    [Fact]
    public async Task SCM14_the_credit_memo_record_shows_no_invoice_and_the_original_invoice_as_text()
    {
        var kernel = NewKernel(null, NewVendor(), Scm1());
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == PurchaseReadNames.CreditMemo);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

        var snapshot = await record.Read(scope, "PC-1", Ct);

        Assert.NotNull(snapshot);
        var values = Assert.IsType<JsonObject>(JsonNode.Parse(Json(snapshot.Values)));
        Assert.Null(values["invoice"]);
        Assert.Equal("A-0999", (string?)values["originalInvoiceNo"]);
        Assert.Equal("2026-10-15", (string?)values["originalInvoiceDate"]);
        Assert.Equal("KR-77", (string?)values["vendorCreditMemoNo"]);
        Assert.Equal(297.60m, (decimal?)values["total"]);
        Assert.True(values.ContainsKey("reversedOn"), "The record must show whether the credit memo is reversed (SCM14, SCM20).");
        Assert.Null(values["reversedOn"]);
    }

    [Fact]
    public async Task SCM14_the_credit_memo_list_shows_it_for_its_vendor_and_under_no_invoice()
    {
        var kernel = NewKernel(null, NewVendor(), P21Invoice(), CreditMemo("PI-1", Nov20, "KR-5"), Scm1());
        var list = Assert.Single(kernel.Catalog.Queries, q => q.Name == PurchaseReadNames.CreditMemoList);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

        var forVendor = await list.Read(scope, new QueryRequest(new Dictionary<string, string> { ["vendorId"] = VendorV.ToString("D") }, null, 10), Ct);
        var forPi1 = await list.Read(scope, new QueryRequest(new Dictionary<string, string> { ["invoiceNo"] = "PI-1" }, null, 10), Ct);

        var rows = forVendor.Rows.Select(r => Assert.IsType<JsonObject>(JsonNode.Parse(Json(r)))).ToArray();
        Assert.Equal(new[] { "PC-2", "PC-1" }, rows.Select(r => (string?)r["number"]).ToArray());
        Assert.True(string.IsNullOrEmpty((string?)rows[0]["invoiceNo"]), "A standalone credit memo has no invoice in the list.");
        Assert.Equal("PI-1", (string?)rows[1]["invoiceNo"]);
        Assert.Equal(new[] { "PC-1" }, forPi1.Rows.Select(r => (string?)JsonNode.Parse(Json(r))!["number"]).ToArray());
    }

    [Fact]
    public void SCM15_an_original_number_of_an_invoice_in_New_Day_is_accepted_and_leaves_that_invoice_uncredited()
    {
        // [SCENARIO] SCM15 (open question 7): a partial credit note of PI-1 (A-1001) comes in as a standalone credit memo.
        var result = WithVendor()
            .GivenExecuted(P21Invoice())
            .When(Standalone(VendorV, "KR-9", Nov20, Line(1m, 40.00m)) with { OriginalInvoiceNo = "A-1001" })
            .ThenNumbers("PC-1");

        Assert.Null(result.Kernel.State<PurchaseInvoiceState>(PurchaseStreams.Invoice(Company, "PI-1"))!.CreditMemoNo);
        Assert.Null(PostedCreditMemo(result).InvoiceNo);
        Assert.Equal(-421.60m + 49.60m, Balance(result.Kernel, EstonianAccounts.Payables, VendorV));
    }
}
