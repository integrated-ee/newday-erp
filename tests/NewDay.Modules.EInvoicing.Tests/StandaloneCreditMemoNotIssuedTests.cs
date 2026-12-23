using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md SCM45 (open question 8, #405): a standalone sales credit memo is posted but not
/// issued in this change: with documents and e-invoicing installed and auto-send on, its posting carries no
/// <c>documents.document-issued</c> and no <c>e-invoice.auto-send-requested</c>, in execute and in simulate. The same
/// kernel does issue and mark a credit memo of an invoice, so the setup is one that would issue. Review follow-up M1
/// (orchestrator, #194): posted or reversed, it is never issued later either: a manual <c>e-invoice.send</c> is refused
/// <c>e-invoice.credit-memo-not-issued</c> and <c>documents.request-render</c> <c>document.credit-memo-not-issued</c>
/// (both on <c>documentNo</c>), and the record offers <i>Send e-invoice</i> only while <c>invoice</c> has a value.
/// </summary>
public sealed class StandaloneCreditMemoNotIssuedTests
{
    /// <summary>The e-invoice refusal of a standalone credit memo (M1).</summary>
    private const string EInvoiceNotIssued = "e-invoice.credit-memo-not-issued";

    /// <summary>The render refusal of a standalone credit memo (M1).</summary>
    private const string DocumentNotIssued = "document.credit-memo-not-issued";

    private static readonly DateOnly Nov25 = new(2026, 11, 25);

    private static PostStandaloneSalesCreditMemo Scm40() =>
        new(Id(), CustomerC, Nov5, "2025-0142", [Line(1m, 100.00m)], OriginalInvoiceDate: new DateOnly(2025, 10, 15));

    [Fact]
    public void SCM45_a_standalone_sales_credit_memo_is_posted_but_not_issued_nor_marked_for_auto_send()
    {
        // [SCENARIO] SCM45: documents and e-invoicing installed, e-invoicing set up with auto-send; SCM40 → posted, not issued.
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true)).When(Scm40());

        Assert.True(result.Executed.Succeeded);
        Assert.Empty(result.Executed.Errors);
        var posted = Assert.IsType<SalesCreditMemoPosted>(Assert.Single(result.Executed.Events, e => e.Event is SalesCreditMemoPosted).Event);
        Assert.Equal(("SC-1", null, "2025-0142"), (posted.No, posted.InvoiceNo, posted.OriginalInvoiceNo));

        foreach (var outcome in new[] { result.Executed, result.Simulated })
        {
            Assert.DoesNotContain(outcome.Events, e => e.Event is DocumentIssued);
            Assert.DoesNotContain(outcome.Events, e => e.Event is EInvoiceAutoSendRequested);
        }

        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is DocumentIssued);
        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is EInvoiceAutoSendRequested);
    }

    [Fact]
    public void SCM45_control_the_same_setup_issues_and_marks_a_credit_memo_of_an_invoice()
    {
        // [SCENARIO] SCM45 control (N104): with the same modules and setup, sales.post-credit-memo of SI-1 is issued and
        // marked, so the absence above is the standalone credit memo's, not the setup's.
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true), Si1()).When(CreditSi1());

        Assert.Contains(result.Executed.Events, e => e.Event is DocumentIssued issued && issued.DocumentNo == "SC-1");
        Assert.Contains(result.Executed.Events, e => e.Event is EInvoiceAutoSendRequested marker && marker.DocumentNo == "SC-1");
    }

    // ---- M1: never issued later, posted or reversed ----------------------------------------------------------------

    [Fact]
    public void SCM45_a_manual_e_invoice_send_of_a_standalone_credit_memo_is_refused()
    {
        // [SCENARIO] SCM45 / M1: e-invoice.send SC-1 (standalone, posted) → e-invoice.credit-memo-not-issued (documentNo).
        WithCompany().GivenExecuted(SetUp(), Scm40())
            .When(Send("SC-1", Sc))
            .ThenRefused(EInvoiceNotIssued, "documentNo");
    }

    [Fact]
    public void SCM45_a_manual_e_invoice_send_of_a_reversed_standalone_credit_memo_is_refused()
    {
        // [SCENARIO] SCM45 / M1: reversed on 25 Nov, then e-invoice.send SC-1 → the same refusal; nothing outbound.
        var result = WithCompany().GivenExecuted(SetUp(), Scm40(), new ReverseSalesCreditMemo(Id(), "SC-1", Nov25))
            .When(Send("SC-1", Sc))
            .ThenRefused(EInvoiceNotIssued, "documentNo");

        Assert.Null(OutboundState(result.Kernel, "SC-1", Sc));
    }

    [Fact]
    public void SCM45_a_render_request_of_a_standalone_credit_memo_is_refused()
    {
        // [SCENARIO] SCM45 / M1: documents.request-render SC-1 → document.credit-memo-not-issued (documentNo); posted or
        // reversed, no render is ever requested.
        WithCompany().GivenExecuted(Scm40())
            .When(new RequestDocumentRender(Id(), DocumentTypes.SalesCreditMemo, "SC-1", "Copy"))
            .ThenRefused(DocumentNotIssued, "documentNo");

        var reversed = WithCompany().GivenExecuted(Scm40(), new ReverseSalesCreditMemo(Id(), "SC-1", Nov25))
            .When(new RequestDocumentRender(Id(), DocumentTypes.SalesCreditMemo, "SC-1"))
            .ThenRefused(DocumentNotIssued, "documentNo");

        Assert.DoesNotContain(reversed.Kernel.Log, e => e.Event is DocumentRenderRequested or DocumentIssued);
    }

    [Fact]
    public void SCM45_control_a_credit_memo_of_an_invoice_can_still_be_sent_and_rendered()
    {
        // [SCENARIO] SCM45 / M1 control (N8, D22): SC-1 of SI-1 is sent and its render can be requested.
        WithCompany().GivenExecuted(SetUp(), Si1(), CreditSi1())
            .When(Send("SC-1", Sc))
            .ThenEventsIn(Outbound("SC-1", Sc), new EInvoiceSendRequested(Sc, "SC-1", 1, FakeChannel.ChannelCode, TestJsonFormat.FormatCode, null, Sc1Model(), "Europe/Tallinn", EInvoiceEnvironments.Local));

        var render = WithCompany().GivenExecuted(Si1(), CreditSi1())
            .When(new RequestDocumentRender(Id(), DocumentTypes.SalesCreditMemo, "SC-1", "Copy"));
        Assert.True(render.Executed.Succeeded);
        Assert.Contains(render.Executed.Events, e => e.Event is DocumentRenderRequested { DocumentNo: "SC-1" });
    }

    [Fact]
    public void SCM45_the_credit_memo_record_offers_send_e_invoice_only_while_it_has_an_invoice()
    {
        // [SCENARIO] SCM45 / M1: on sales-credit-memo, "Send e-invoice" carries a condition on the record's invoice field
        // that offers it only while the field has a value. UnlessField would do the opposite (hide it on every credit
        // memo of an invoice), and WhenField/WhenEquals compares with one fixed value; so the condition is neither.
        var record = Assert.Single(NewKernel(null).Catalog.RecordReads, r => r.Entity == SalesReadNames.CreditMemo);
        var send = Assert.Single(record.Actions, a => a.Command == "e-invoice.send");

        Assert.NotEqual("invoice", send.UnlessField);
        Assert.Null(send.WhenField);
        // The condition's member is the implementation's to name (a string or a list of field names); it must name 'invoice'.
        var conditions = typeof(RecordAction).GetProperties()
            .Where(p => p.Name is not (nameof(RecordAction.Command) or nameof(RecordAction.Prefill) or nameof(RecordAction.Labels)))
            .Where(p => p.GetValue(send) switch
            {
                string field => field == "invoice",
                IEnumerable<string> fields => fields.Contains("invoice"),
                _ => false,
            })
            .ToArray();
        Assert.True(conditions.Length == 1, $"Send e-invoice on a credit memo must be offered only while 'invoice' has a value; its conditions: {Json(send)}.");

        // The sales invoice record keeps offering it unconditionally.
        var invoice = Assert.Single(NewKernel(null).Catalog.RecordReads, r => r.Entity == SalesReadNames.Invoice);
        var sendInvoice = Assert.Single(invoice.Actions, a => a.Command == "e-invoice.send");
        Assert.Equal((null, null), (sendInvoice.WhenField, sendInvoice.UnlessField));
    }
}
