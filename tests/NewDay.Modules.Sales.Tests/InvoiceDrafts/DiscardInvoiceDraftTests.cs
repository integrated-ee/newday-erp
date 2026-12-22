using NewDay.Kernel;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.InvoiceDrafts.DraftKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>docs/specs/sales-invoice-drafts.md section 2 (#350), DR20–DR22: <c>sales.discard-invoice-draft</c>.</summary>
public sealed class DiscardInvoiceDraftTests
{
    [Fact]
    public async Task DR20_a_discarded_draft_leaves_the_list_and_keeps_its_record_and_history()
    {
        // [SCENARIO] DR20.
        var kernel = DraftBooks(SaveD(), SaveX(E));
        var outside = Outside(kernel);

        var result = Ok(kernel, Discard(D));

        var emitted = Assert.Single(result.Events);
        Assert.Equal((Stream(D), (Event)new SalesInvoiceDraftDiscarded(D)), (emitted.Stream, emitted.Event));
        Assert.Equal((SalesInvoiceDraftStatus.Discarded, (string?)null), (StateOf(kernel, D).Status, StateOf(kernel, D).InvoiceNo));
        Assert.Equal(outside, Outside(kernel));

        Assert.Equal([E], await ListedAsync(kernel));
        var (record, version) = await RecordAsync(kernel, D);
        Assert.Equal(("discarded", 2L, 350.00m, 2), (Text(record["status"]), version, Dec(record["net"]), record["lines"]!.AsArray().Count));
        var history = await kernel.Explainer().GetHistoryAsync(Kernel.Testing.TestContexts.Default, new HistoryRequest(Stream(D)), Ct);
        Assert.Equal(["sales.save-invoice-draft", "sales.discard-invoice-draft"], history.Changes.OrderBy(c => c.ToVersion).Select(c => c.CommandName));
    }

    [Fact]
    public void DR21_a_discard_names_the_current_version()
    {
        // [SCENARIO] DR21.
        var kernel = DraftBooks(SaveD(), Resave(D, 1, first: 4m));

        Conflict(Refused(kernel, Discard(D, 1)), 2);
        VersionRequired(Refused(kernel, Discard(D, null)));

        AssertOpen(kernel, D, version: 2, net: 450.00m);
    }

    [Fact]
    public void DR22_a_closed_draft_cannot_be_discarded()
    {
        // [SCENARIO] DR22.
        var kernel = DraftBooks(SaveD(), SaveX(E), Discard(D), PostX(E));

        Closed(Refused(kernel, Discard(D, 2)), "discarded");
        Closed(Refused(kernel, Discard(E, 2)), "posted", "SI-1");
        NotFound(Refused(kernel, Discard(Id())));
    }

    [Fact]
    public void A_retried_discard_returns_the_original_result()
    {
        // [SCENARIO] K4 on the discard: the retry is not refused as closed.
        var kernel = DraftBooks(SaveD());
        var discard = Discard(D);
        Ok(kernel, discard);

        var again = kernel.Execute(Kernel.Testing.TestContexts.Default, CommandPlan.Of(discard));

        Assert.True(again.Committed && again.Duplicate, Json(again.Errors));
        Assert.Equal(2, EventsOf(kernel, D).Length);
    }
}
