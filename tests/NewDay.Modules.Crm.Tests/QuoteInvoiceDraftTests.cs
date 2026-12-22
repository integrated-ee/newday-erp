using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// docs/specs/sales-invoice-drafts.md DR38 (its note), DR39 and DR46 (#350): invoice drafts that name an accepted quote. The
/// CRM module's defaulter and validator run at the posting only, and do so before the draft check.
/// </summary>
public sealed class QuoteInvoiceDraftTests
{
    private static readonly Guid D1 = new("00000000-0000-4000-8000-0000003500d1");

    private static readonly Guid D2 = new("00000000-0000-4000-8000-0000003500d2");

    private static readonly Command[] AcceptedQ = [NewQuote(reference: "RFQ-7"), Issue(), Accept(Nov5)];

    private static StreamId Stream(Guid draft) => SalesStreams.InvoiceDraft(Company, draft);

    private static SaveSalesInvoiceDraft Draft(Guid id) => new(
        id, CustomerC, [.. R27Lines().Select(l => new SalesInvoiceDraftLine(l.Description, l.Quantity, l.UnitPrice, l.ProductGroup, l.TaxCategory))], Reference: "RFQ-7", QuoteId: QuoteQ);

    private static PostSalesInvoice Post(Guid draft, long version = 1) => InvoiceFromQuote(lines: R27Lines()) with { DraftId = draft, DraftVersion = version };

    private static SalesInvoiceDraftState StateOf(InMemoryKernel kernel, Guid draft) => State<SalesInvoiceDraftState>(kernel, Stream(draft)) ?? throw new InvalidOperationException("No draft.");

    [Fact]
    public void DR39_two_drafts_of_one_quote_give_one_invoice_and_the_other_draft_stays_open()
    {
        // [SCENARIO] DR39.
        var kernel = NewKernel([.. AcceptedQ, Draft(D1), Draft(D2)]);
        Assert.Null(State<SalesQuoteState>(kernel, CrmStreams.Quote(Company, QuoteQ))!.InvoiceNo);

        var posted = Try(kernel, Post(D1));
        Assert.True(posted.Committed, Json(posted.Errors));
        Assert.Equal("SI-1", State<SalesQuoteState>(kernel, CrmStreams.Quote(Company, QuoteQ))!.InvoiceNo);
        Assert.Equal((SalesInvoiceDraftStatus.Posted, "SI-1"), (StateOf(kernel, D1).Status, StateOf(kernel, D1).InvoiceNo));

        Refused(Try(kernel, Post(D2)), CrmErrors.QuoteAlreadyInvoiced, "quoteId");
        Assert.Equal(SalesInvoiceDraftStatus.Draft, StateOf(kernel, D2).Status);
        Assert.Single(kernel.Journal);

        Assert.True(Try(kernel, new DiscardSalesInvoiceDraft(Id(), D2, 1)).Committed);
        Assert.Equal(SalesInvoiceDraftStatus.Discarded, StateOf(kernel, D2).Status);
    }

    [Fact]
    public void DR38_a_posted_draft_of_a_quote_is_refused_by_the_quote_first()
    {
        // [SCENARIO] DR38's note: validators run before the handler, so the code is the quote's.
        var kernel = NewKernel([.. AcceptedQ, Draft(D1), Post(D1)]);

        Refused(Try(kernel, Post(D1, 2)), CrmErrors.QuoteAlreadyInvoiced, "quoteId");

        Assert.Single(kernel.Journal);
    }

    [Fact]
    public void DR101_saving_and_discarding_a_draft_of_a_quote_do_not_touch_the_quote()
    {
        // [INVARIANT] DR101, the quote.
        var kernel = NewKernel(AcceptedQ);
        var quote = kernel.Load(CrmStreams.Quote(Company, QuoteQ)).Version;

        Run(kernel, Draft(D1));
        Run(kernel, new DiscardSalesInvoiceDraft(Id(), D1, 1));

        Assert.Equal(quote, kernel.Load(CrmStreams.Quote(Company, QuoteQ)).Version);
        Assert.True(Try(kernel, InvoiceFromQuote()).Committed);
    }

    [Fact]
    public async Task DR46_a_draft_without_a_currency_or_lines_takes_the_quotes_at_the_posting()
    {
        // [SCENARIO] DR46, decision 17: the record gives back no currency, so the quote's is used, not the base currency.
        var kernel = NewKernel(
            CreateUsd(), UsdRate(Day("2026-01-01"), 0.92m), NewQuote(lines: [Line(1m, 100.00m)], currency: Usd), Issue(), Accept(Nov5), new SaveSalesInvoiceDraft(D1, CustomerC, QuoteId: QuoteQ));
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var snapshot = await Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == SalesReadNames.InvoiceDraft).Read(scope, D1.ToString("D"), Ct);
        var record = JsonNode.Parse(KernelJson.Serialize(snapshot!.Values))!.AsObject();
        Assert.Null(record["currency"]);
        Assert.Empty(record["lines"]!.AsArray());
        var quote = record["quoteId"] is JsonObject reference ? reference["id"] : record["quoteId"];

        var posted = Try(kernel, new PostSalesInvoice(Id(), CustomerC, Nov5, [], Currency: record["currency"]?.GetValue<string>(), QuoteId: Guid.Parse(quote!.GetValue<string>()), DraftId: D1, DraftVersion: snapshot.Version));

        Assert.True(posted.Committed, Json(posted.Errors));
        var invoice = Assert.Single(posted.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
        Assert.Equal((Usd, 100.00m, 114.08m), (invoice.Currency, invoice.Net, invoice.TotalAccounting));
        Assert.Equal("Consulting", Assert.Single(invoice.Lines).Description);
        Assert.Equal(0m, StateOf(kernel, D1).Content.Net);
        Assert.Equal(SalesInvoiceDraftStatus.Posted, StateOf(kernel, D1).Status);
    }
}
