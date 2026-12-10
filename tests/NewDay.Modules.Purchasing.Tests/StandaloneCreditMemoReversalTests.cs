using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;
using static NewDay.Modules.Purchasing.Tests.StandaloneCreditMemoData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md SCM20–SCM24 and SCM70–SCM72 (#405): <c>purchase.reverse-credit-memo</c> is the
/// compensating command of a standalone credit memo (design rule 4): the same number, its own date, the credit memo's
/// entry negated at its rates and exchange rate, the vendor's number freed. And the module's surface for both commands.
/// </summary>
public sealed class StandaloneCreditMemoReversalTests
{
    private const string Reversed = "purchase.credit-memo-reversed";

    [Fact]
    public void SCM20_reversing_PC_1_posts_its_entry_negated_under_the_same_number_on_its_own_date()
    {
        // [SCENARIO] SCM20.
        var result = WithVendor()
            .GivenExecuted(Scm1())
            .When(Reverse("PC-1", Nov25))
            .ThenNumbers()
            .ThenLines(
                (EstonianAccounts.Payables, -297.60m),
                (EstonianAccounts.Purchases, 200.00m),
                (OtherExpenses, 40.00m),
                (EstonianAccounts.VatDeductible, 57.60m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("PC-1", Nov25), (entry.DocumentNo, entry.PostingDate));
        Assert.Equal(PurchaseStreams.Party(VendorV), entry.Lines[0].Party);
        Assert.Equal(0m, Balance(result.Kernel, EstonianAccounts.Payables, VendorV));

        var reversed = Assert.Single(EventsNamed(result.Executed, Reversed));
        Assert.Equal(PurchaseStreams.CreditMemo(Company, "PC-1"), Assert.Single(result.Executed.Events, e => e.Event == reversed).Stream);
        var json = Assert.IsType<JsonObject>(JsonNode.Parse(Json(reversed)));
        Assert.Equal(("PC-1", "2026-11-25", "2026-11-25"), ((string?)json["no"], (string?)json["postingDate"], (string?)json["vatDate"]));
        Assert.Equal((240.00m, 57.60m, 297.60m), ((decimal?)json["net"], (decimal?)json["tax"], (decimal?)json["total"]));
        var tax = Assert.Single(json["taxLines"]!.AsArray());
        Assert.Equal(("2026-11-25", 57.60m), ((string?)tax!["taxDate"], (decimal?)tax["amountAccounting"]));
        Assert.Equal(1L, result.Kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo));
    }

    [Fact]
    public async Task SCM20_the_record_shows_when_the_credit_memo_was_reversed()
    {
        var kernel = NewKernel(null, NewVendor(), Scm1(), Reverse("PC-1", Nov25));
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == PurchaseReadNames.CreditMemo);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

        var snapshot = await record.Read(scope, "PC-1", Ct);

        Assert.NotNull(snapshot);
        Assert.Equal("2026-11-25", (string?)JsonNode.Parse(Json(snapshot.Values))!["reversedOn"]);
    }

    [Fact]
    public void SCM21_a_foreign_credit_note_reverses_at_its_own_rate_even_after_the_rate_changed()
    {
        // [SCENARIO] SCM21: 0.90 from 25 Nov must not leave a balance on A.
        var result = WithAll()
            .GivenExecuted(Scm5(), UsdRate(Nov25, 0.90m))
            .When(Reverse("PC-1", Nov30))
            .ThenLines(
                (EstonianAccounts.Payables, -187.01m),
                (OtherExpenses, 187.01m),
                (EstonianAccounts.VatDeductible, 44.88m),
                (EstonianAccounts.ReverseChargeVatPayable, -44.88m))
            .ThenLedgerBalances();

        Assert.Equal(new decimal?[] { -216.20m, 216.20m, 51.89m, -51.89m }, Assert.Single(result.Executed.JournalEntries).Lines.Select(l => l.SourceAmount?.Amount).ToArray());
        Assert.Equal(0m, Balance(result.Kernel, EstonianAccounts.Payables, VendorA));
        Assert.Equal(0m, SourceBalance(result.Kernel, EstonianAccounts.Payables, VendorA, Usd));
    }

    [Fact]
    public void SCM22_a_credit_memo_can_be_reversed_once() =>
        WithVendor().GivenExecuted(Scm1(), Reverse("PC-1", Nov25)).When(Reverse("PC-1", Nov25)).ThenRefused("purchase-credit-memo.already-reversed", "creditMemoNo");

    [Theory]
    [InlineData("PC-9")]
    [InlineData("PI-1")]
    [InlineData("")]
    public void SCM22_an_unknown_credit_memo_is_refused(string number) =>
        WithVendor().GivenExecuted(P21Invoice(), Scm1()).When(Reverse(number, Nov25)).ThenRefused("purchase-credit-memo.not-found", "creditMemoNo");

    [Fact]
    public void SCM22_a_credit_memo_of_an_invoice_is_refused_suggesting_posting_the_invoice_again()
    {
        var result = WithVendor()
            .GivenExecuted(P21Invoice(), CreditMemo("PI-1", Nov20))
            .When(Reverse("PC-1", Nov25))
            .ThenRefused("purchase-credit-memo.credits-an-invoice", "creditMemoNo");

        Assert.Equal("purchase.post-invoice", Error(result, "purchase-credit-memo.credits-an-invoice").Suggestion?.Command);
    }

    [Fact]
    public void SCM22_a_reversal_dated_before_the_credit_memo_is_refused() =>
        WithVendor().GivenExecuted(Scm1()).When(Reverse("PC-1", new DateOnly(2026, 11, 19))).ThenRefused("purchase-credit-memo.reverse-before-credit-memo", "postingDate");

    [Fact]
    public void SCM22_a_reversal_in_a_closed_period_is_refused_and_the_credit_memo_stays()
    {
        var result = WithVendor()
            .GivenExecuted(Scm1(), new ClosePeriod(Id(), new DateOnly(2026, 11, 1)))
            .When(Reverse("PC-1", Nov25))
            .ThenRefused(PeriodErrorCodes.Closed);

        Assert.Single(EntriesOf(result.Kernel, "PC-1"));
        Assert.Equal(297.60m, Balance(result.Kernel, EstonianAccounts.Payables, VendorV));
    }

    [Fact]
    public void SCM23_reversing_frees_the_vendors_credit_memo_number() =>
        WithVendor().GivenExecuted(Scm1(), Reverse("PC-1", Nov25)).When(Scm1()).ThenNumbers("PC-2");

    [Fact]
    public void SCM24_a_retried_reversal_is_a_duplicate()
    {
        var reverse = Reverse("PC-1", Nov25);
        var kernel = NewKernel(null, NewVendor(), Scm1(), reverse);

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(reverse));

        Assert.True(again.Duplicate, "The retry must be a duplicate, got " + Json(again.Errors));
        Assert.Equal(2, EntriesOf(kernel, "PC-1").Length);
    }

    // --- surface (SCM60, SCM70–SCM72 in the module) ----------------------------------------------------------

    [Fact]
    public void SCM60_the_module_handles_the_two_new_commands()
    {
        var commands = ModuleCatalog.Build(AllModules()).Commands;

        Assert.Equal("purchase.post-standalone-credit-memo", commands.GetValueOrDefault(typeof(PostStandalonePurchaseCreditMemo)));
        Assert.Equal("purchase.reverse-credit-memo", commands.GetValueOrDefault(typeof(ReversePurchaseCreditMemo)));
    }

    [Fact]
    public void SCM70_the_module_ships_the_designed_standalone_credit_memo_form()
    {
        var views = ModuleCatalog.Build(AllModules()).Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

        Assert.True(views.ContainsKey("purchase.standalone-credit-memo"), "The view purchase.standalone-credit-memo must be registered.");
        var view = views["purchase.standalone-credit-memo"];
        Assert.Equal(("form", "purchase.post-standalone-credit-memo", "journal-lines"), (view.GetProperty("kind").GetString(), view.GetProperty("command").GetString(), view.GetProperty("preview").GetString()));
        Assert.Equal(("Purchase credit memo with lines", "Ostu kreeditarve ridadega"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        var fields = view.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("fields").EnumerateArray()).Select(f => f.GetProperty("field").GetString()).ToArray();
        Assert.Equal(new[] { "vendorId", "vendorCreditMemoNo", "currency", "documentDate", "postingDate", "originalInvoiceNo", "originalInvoiceDate", "lines" }, fields);
        var totals = view.GetProperty("totals").EnumerateArray().Select(t => (t.GetProperty("event").GetString(), t.GetProperty("field").GetString())).ToArray();
        Assert.Equal(new (string?, string?)[] { ("purchase.credit-memo-posted", "net"), ("purchase.credit-memo-posted", "tax"), ("purchase.credit-memo-posted", "total") }, totals);

        var list = views["purchase.credit-memo-list"];
        Assert.Equal("purchase.standalone-credit-memo", list.GetProperty("create").GetProperty("view").GetString());
    }

    [Fact]
    public void SCM72_the_vendor_record_offers_a_new_credit_memo_and_a_credit_memo_record_offers_reverse()
    {
        var catalog = ModuleCatalog.Build(AllModules());

        var vendor = Assert.Single(catalog.RecordReads, r => r.Entity == PurchaseReadNames.Vendor);
        var create = Assert.Single(vendor.Actions, a => a.Command == "purchase.post-standalone-credit-memo");
        Assert.Equal("$self", create.Prefill["vendorId"]);

        var creditMemo = Assert.Single(catalog.RecordReads, r => r.Entity == PurchaseReadNames.CreditMemo);
        var reverse = Assert.Single(creditMemo.Actions, a => a.Command == "purchase.reverse-credit-memo");
        Assert.Equal(("$self", "$today"), (reverse.Prefill["creditMemoNo"], reverse.Prefill["postingDate"]));
        // Only while standalone and not reversed: the action carries a condition.
        Assert.True(reverse.WhenField is not null || reverse.UnlessField is not null, "Reverse must be offered only on a standalone credit memo that is not reversed.");
    }
}
