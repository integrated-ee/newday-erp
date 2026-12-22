using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.InvoiceDrafts.DraftKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>
/// docs/specs/sales-invoice-drafts.md section 3 (#350): <c>sales.post-invoice</c> with <c>draftId</c> and
/// <c>draftVersion</c>. The invoice is what the command says; the draft closes in the same step. DR35 (the API reader) is in
/// the host tests, DR39 and DR46 (quotes) in the CRM tests, DR41 and DR42 in <see cref="InvoiceDraftPostgresTests"/>.
/// </summary>
public sealed class PostInvoiceDraftTests
{
    private static SalesInvoicePosted Invoice(ExecutionResult result) => Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());

    private static (string Account, decimal Amount)[] Lines(ExecutionResult result) => AccountsAndAmounts(Assert.Single(result.JournalEntries));

    [Fact]
    public async Task DR30_posting_a_draft_posts_the_invoice_and_closes_the_draft_in_the_same_step()
    {
        // [SCENARIO] DR30.
        var kernel = DraftBooks(SaveD());

        var result = Ok(kernel, PostX(D));

        Assert.Equal([(EstonianAccounts.Receivables, 434.00m), (EstonianAccounts.Revenue, -350.00m), (EstonianAccounts.VatPayable, -84.00m)], Lines(result));
        Assert.Equal(["SI-1"], result.Numbers.Select(n => n.Value));
        Assert.Equal(new DateOnly(2027, 1, 5), Invoice(result).DueDate);

        // One step, the closing event after the invoice, on the draft's stream.
        var step = Assert.Single(result.Steps);
        Assert.Equal((Stream(D), (Event)new SalesInvoiceDraftPosted(D, "SI-1")), (step.Events[^1].Stream, step.Events[^1].Event));
        Assert.Equal(SI(1), step.Events[0].Stream);
        Assert.Single(result.Events, e => e.Event is SalesInvoiceDraftPosted);

        Assert.Equal((SalesInvoiceDraftStatus.Posted, "SI-1", 2L), (StateOf(kernel, D).Status, StateOf(kernel, D).InvoiceNo, VersionOf(kernel, D)));
        Assert.Empty(await ListedAsync(kernel));
        var (record, _) = await RecordAsync(kernel, D);
        Assert.Equal(("posted", "SI-1"), (Text(record["status"]), RefId(record["invoiceNo"])));
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void DR31_the_same_command_without_the_draft_gives_the_same_invoice_and_leaves_the_draft_open()
    {
        // [SCENARIO] DR31.
        var kernel = DraftBooks(SaveD());
        var twin = kernel.Replay();
        var post = PostX(D);

        var with = Ok(kernel, post);
        var without = Ok(twin, post with { DraftId = null, DraftVersion = null });

        Assert.Equal(Json(with.Events.Where(e => e.Event is not SalesInvoiceDraftPosted)), Json(without.Events));
        Assert.Equal(Json(with.JournalEntries), Json(without.JournalEntries));
        Assert.Equal(Json(with.Numbers), Json(without.Numbers));
        AssertOpen(twin, D);
    }

    [Fact]
    public async Task DR32_the_invoice_is_what_the_command_says_and_the_draft_keeps_what_was_saved()
    {
        // [SCENARIO] DR32.
        var kernel = DraftBooks(SaveD());

        var result = Ok(kernel, PostX(D, first: 4m));

        Assert.Equal(450.00m, Invoice(result).Net);
        Assert.Equal((SalesInvoiceDraftStatus.Posted, 350.00m), (StateOf(kernel, D).Status, StateOf(kernel, D).Content.Net));
        Assert.Equal(350.00m, Dec((await RecordAsync(kernel, D)).Values["net"]));
    }

    [Fact]
    public async Task DR33_the_tax_rate_is_that_of_the_posting()
    {
        // [SCENARIO] DR33.
        var kernel = DraftBooks(SaveD(), new SetTaxRate(Id(), EstonianTaxCategories.Standard, new DateOnly(2027, 1, 1), 25m));
        var (record, version) = await RecordAsync(kernel, D);

        var invoice = Invoice(Ok(kernel, PostBack(record, version, new DateOnly(2027, 1, 4))));

        Assert.Equal((350.00m, 87.50m, 437.50m), (invoice.Net, invoice.Tax, invoice.Total));
    }

    [Fact]
    public async Task DR34_the_exchange_rate_is_that_of_the_posting()
    {
        // [SCENARIO] DR34.
        var kernel = DraftBooks(
            CreateUsd(), UsdRate(new DateOnly(2026, 12, 1), 0.92m), new SaveSalesInvoiceDraft(D, C1, [DLine(1m, 100.00m, "Consulting")], Currency: Usd), UsdRate(Dec22, 0.90m));
        var (record, version) = await RecordAsync(kernel, D);

        var result = Ok(kernel, PostBack(record, version, Dec22));

        Assert.Equal([(EstonianAccounts.Receivables, 111.60m), (EstonianAccounts.Revenue, -90.00m), (EstonianAccounts.VatPayable, -21.60m)], Lines(result));
        Assert.Equal((Usd, 0.90m), (Invoice(result).Currency, Invoice(result).ExchangeRate));
    }

    [Fact]
    public void DR36_a_blocked_customer_refuses_the_posting_and_the_draft_stays_open()
    {
        // [SCENARIO] DR36, the customer.
        var kernel = DraftBooks(SaveD(), new UpdateCustomer(Id(), C1, Blocked: true));

        Has(Refused(kernel, PostX(D)), SalesErrors.CustomerBlocked, "customerId");

        AssertOpen(kernel, D);
        Assert.Equal(0, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void DR36_a_closed_period_refuses_the_posting_and_the_draft_stays_open()
    {
        // [SCENARIO] DR36, the period: nothing is refused at the save either.
        var kernel = DraftBooks(SaveD(), new ClosePeriod(Id(), new DateOnly(2026, 12, 1)));

        Assert.Contains(Refused(kernel, PostX(D)), e => e.Code == PeriodErrorCodes.Closed);

        AssertOpen(kernel, D);
        Assert.Equal(0, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
        Ok(kernel, PostX(D, on: new DateOnly(2027, 1, 4))); // January is open: the same draft posts there
    }

    [Fact]
    public void DR37_a_posting_names_the_drafts_current_version_and_that_is_the_only_error()
    {
        // [SCENARIO] DR37: alone, also when a line is wrong too.
        var kernel = DraftBooks(SaveD(), Resave(D, 1, first: 4m));

        foreach (var first in new[] { 3m, -1m })
        {
            Conflict(Refused(kernel, PostX(D, 1, first)), 2);
            Conflict(Refused(kernel, PostX(D, 3, first)), 2);
            VersionRequired(Refused(kernel, PostX(D, null, first)));
        }

        Assert.Empty(Invoices(kernel));
        AssertOpen(kernel, D, version: 2, net: 450.00m);
    }

    [Fact]
    public void DR38_a_draft_becomes_at_most_one_invoice()
    {
        // [SCENARIO] DR38.
        var kernel = DraftBooks(SaveD(), SaveX(E), PostX(D), Discard(E));

        Closed(Refused(kernel, PostX(D, 1)), "posted", "SI-1");
        Closed(Refused(kernel, PostX(D, 2)), "posted", "SI-1");
        Closed(Refused(kernel, PostX(E, 2)), "discarded");
        NotFound(Refused(kernel, PostX(Id())));

        Assert.Single(Invoices(kernel));
    }

    [Fact]
    public void DR40_a_retried_posting_returns_the_original_result()
    {
        // [SCENARIO] DR40: not refused as closed.
        var kernel = DraftBooks(SaveD());
        var post = PostX(D);
        var first = Ok(kernel, post);

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(post));

        Assert.True(again.Committed && again.Duplicate, Json(again.Errors));
        Assert.Equal(Json(first.Events), Json(again.Events));
        Assert.Single(Invoices(kernel));
        Assert.Single(EventsOf(kernel, D), e => e is SalesInvoiceDraftPosted);
    }

    [Fact]
    public void DR43_crediting_the_invoice_does_not_reopen_the_draft()
    {
        // [SCENARIO] DR43.
        var kernel = DraftBooks(SaveD(), PostX(D));

        var result = Ok(kernel, CreditMemo("SI-1", Dec22));

        Assert.Equal([(EstonianAccounts.Receivables, -434.00m), (EstonianAccounts.Revenue, 350.00m), (EstonianAccounts.VatPayable, 84.00m)], Lines(result));
        Assert.Equal((SalesInvoiceDraftStatus.Posted, "SI-1", 2L), (StateOf(kernel, D).Status, StateOf(kernel, D).InvoiceNo, VersionOf(kernel, D)));
        Closed(Refused(kernel, PostX(D, 2)), "posted", "SI-1");
    }

    [Fact]
    public void DR44_one_plan_cannot_post_a_draft_twice()
    {
        // [SCENARIO] DR44: the second step sees the first one's closing event.
        var kernel = DraftBooks(SaveD());
        var plan = new[] { PostX(D), PostX(D) };

        Refused(kernel, plan);
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(plan));

        Assert.Empty(simulated.Steps[0].Errors);
        Closed(simulated.Steps[1].Errors, "posted", "SI-1");
        AssertOpen(kernel, D);
        Assert.Empty(kernel.Journal);
    }

    [Fact]
    public void One_plan_can_save_a_draft_and_post_it()
    {
        // [SCENARIO] decisions 5 and 6 inside a plan: the draft of the first step is at version 1 in the second.
        var kernel = DraftBooks();

        Ok(kernel, SaveD(), PostX(D));

        Assert.Equal((SalesInvoiceDraftStatus.Posted, "SI-1"), (StateOf(kernel, D).Status, StateOf(kernel, D).InvoiceNo));
    }

    [Fact]
    public void DR45_simulating_shows_what_execute_would_write_and_writes_nothing()
    {
        // [SCENARIO] DR45.
        var kernel = DraftBooks(SaveD());
        var before = Snapshot(kernel);

        for (var i = 0; i < 3; i++)
        {
            var preview = kernel.Simulate(TestContexts.Default, CommandPlan.Of(PostX(D)));
            Assert.True(preview.Succeeded && !preview.Committed, Json(preview.Errors));
            Assert.Equal(["SI-1"], preview.Numbers.Select(n => n.Value));
            Assert.Equal([(EstonianAccounts.Receivables, 434.00m), (EstonianAccounts.Revenue, -350.00m), (EstonianAccounts.VatPayable, -84.00m)], Lines(preview));
            Assert.Equal(new SalesInvoiceDraftPosted(D, "SI-1"), preview.Events[^1].Event);
        }

        Assert.Equal(450.00m, Saved(kernel.Simulate(TestContexts.Default, CommandPlan.Of(Resave(D, 1, first: 4m))), D).Net);
        Assert.Equal(new SalesInvoiceDraftDiscarded(D), Assert.Single(kernel.Simulate(TestContexts.Default, CommandPlan.Of(Discard(D))).Events).Event);

        Assert.Equal(before, Snapshot(kernel));
        AssertOpen(kernel, D);
    }

    [Fact]
    public void Decision_6_a_version_without_a_draft_is_ignored_when_posting()
    {
        // [SCENARIO] decision 6.
        var kernel = DraftBooks(SaveD());

        var result = Ok(kernel, PostX() with { DraftVersion = 9 });

        Assert.Equal("SI-1", Invoice(result).No);
        AssertOpen(kernel, D);
    }

    /// <summary>
    /// The canonical JSON of a posting as the version before #350 wrote it: every optional member as null, no draft member.
    /// </summary>
    private const string CanonicalBeforeDrafts = """{"customerId":"00000000-0000-4000-8000-00000000c0c1","postingDate":"2026-11-05","lines":[{"description":"Consulting","quantity":3,"unitPrice":100,"productGroup":"SERVICES","taxCategory":"STANDARD","dimensions":null,"shipmentNo":null,"shipmentLineNo":null,"supplyDate":null,"personText":null},{"description":"Travel","quantity":1,"unitPrice":50,"productGroup":"SERVICES","taxCategory":"STANDARD","dimensions":null,"shipmentNo":null,"shipmentLineNo":null,"supplyDate":null,"personText":null}],"documentDate":null,"supplyDate":null,"dueDate":null,"currency":null,"reference":null,"quoteId":null,"custom":null,"issuedNo":null,"commandId":"00000000-0000-4000-8000-000000350047"}""";

    private static readonly PostSalesInvoice BeforeDrafts = new(
        new Guid("00000000-0000-4000-8000-000000350047"), CustomerC, Nov5, [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")]);

    [Fact]
    public void DR47_a_posting_without_a_draft_keeps_the_canonical_json_it_had_before()
    {
        // [SCENARIO] DR47, decision 18.
        var read = JsonSerializer.Deserialize<PostSalesInvoice>(CanonicalBeforeDrafts, KernelJson.Options)!;

        Assert.Equal(CanonicalBeforeDrafts, KernelJson.Canonical(read));
        Assert.Equal(CanonicalBeforeDrafts, KernelJson.Canonical(BeforeDrafts));

        // The fingerprint wraps the same members with the tenant and the company, after the command's type discriminator.
        Assert.Contains(CanonicalBeforeDrafts[1..], KernelIdempotency.CommandFingerprint(TestContexts.Default, read), StringComparison.Ordinal);
    }

    [Fact]
    public void DR47_a_posting_with_a_draft_has_another_fingerprint()
    {
        // The other side of DR47: the draft members are part of the caller's intent when given.
        var with = KernelIdempotency.CommandFingerprint(TestContexts.Default, BeforeDrafts with { DraftId = D, DraftVersion = 1 });

        Assert.NotEqual(KernelIdempotency.CommandFingerprint(TestContexts.Default, BeforeDrafts), with);
        Assert.NotEqual(KernelIdempotency.CommandFingerprint(TestContexts.Default, BeforeDrafts with { DraftId = D, DraftVersion = 2 }), with);
    }

    [Fact]
    public void DR47_one_command_id_with_and_without_the_draft_is_a_reused_id()
    {
        // [SCENARIO] K4 with the new members: a retry may not quietly drop the draft.
        var kernel = DraftBooks(SaveD());
        var post = PostX(D);
        Ok(kernel, post);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(post with { DraftId = null, DraftVersion = null }));

        Assert.False(result.Committed);
        Assert.Equal("kernel.command-id-reused", Assert.Single(result.Errors).Code);
        Assert.Single(Invoices(kernel));
    }
}
