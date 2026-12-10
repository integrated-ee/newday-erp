using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md IN26–IN29 (#409 review M1, orchestrator decision logged on #194): a
/// sales invoice or credit memo posted with an <c>issuedNo</c> was issued elsewhere, so New Day never e-invoices it: auto
/// send does not mark its posting, and a manual <c>e-invoice.send</c> is refused <c>e-invoice.issued-elsewhere</c>. A
/// credit memo issued under SC-n of an invoice issued elsewhere is sent, and names the invoice by its issued number.
/// </summary>
public sealed class IssuedElsewhereTests
{
    /// <summary>The refusal code of the decision (no constant exists yet; the implementer adds it to <see cref="EInvoiceErrors"/>).</summary>
    private const string IssuedElsewhere = "e-invoice.issued-elsewhere";

    private static PostSalesInvoice IssuedSi1(string issuedNo = "MA2600040") => Si1() with { IssuedNo = issuedNo };

    private static bool IsMarker(EmittedEvent e) => e.Event is EInvoiceAutoSendRequested;

    [Fact]
    public void IN26_an_invoice_issued_elsewhere_is_not_marked_for_auto_send_executed_simulated_or_logged()
    {
        // [SCENARIO] IN26.
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true)).When(IssuedSi1());

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal("MA2600040", Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).IssuedNo);
        Assert.DoesNotContain(result.Executed.Events, IsMarker);
        Assert.DoesNotContain(result.Simulated.Events, IsMarker);
        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is EInvoiceAutoSendRequested);
    }

    [Fact]
    public void IN26_a_credit_memo_issued_elsewhere_is_not_marked_either()
    {
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true), Si1()).When(CreditSi1() with { IssuedNo = "MA2600050" });

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.DoesNotContain(result.Executed.Events, IsMarker);
        Assert.DoesNotContain(result.Simulated.Events, IsMarker);
        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is EInvoiceAutoSendRequested { DocumentNo: "SC-1" });
    }

    [Fact]
    public void IN26_control_without_an_issued_number_the_posting_is_marked()
    {
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true)).When(Si1());

        Assert.Single(result.Executed.Events, IsMarker);
        Assert.Single(result.Simulated.Events, IsMarker);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IN27_sending_a_document_issued_elsewhere_is_refused_and_writes_nothing(bool creditMemo)
    {
        // [SCENARIO] IN27: field the document number; no attempt, nothing on the outbound stream.
        var kernel = NewKernel(null, SetUp(), IssuedSi1());
        if (creditMemo)
        {
            RunOk(kernel, CreditSi1() with { IssuedNo = "MA2600050" });
        }

        var (number, type) = creditMemo ? ("SC-1", Sc) : ("SI-1", Si);
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(SignIn(kernel, Person), CommandPlan.Of(Send(number, type)));
        var executed = Run(kernel, Send(number, type));

        foreach (var result in new[] { simulated, executed })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((IssuedElsewhere, "documentNo"), (error.Code, error.Field));
            Assert.Empty(result.Events);
        }

        Assert.Equal(log, kernel.Log.Count);
        Assert.Null(OutboundState(kernel, number, type));
    }

    [Fact]
    public void IN27_control_without_an_issued_number_the_send_is_requested()
    {
        var kernel = NewKernel(null, SetUp(), Si1());

        var executed = RunOk(kernel, Send());

        Assert.Equal("SI-1", OneEvent<EInvoiceSendRequested>(executed).DocumentNo);
    }

    [Fact]
    public void IN28_a_credit_memo_issued_under_SC_1_of_an_invoice_issued_elsewhere_is_sent_naming_the_issued_number()
    {
        // [SCENARIO] IN28: the credit note's preceding invoice (BG-3) is the number the customer received.
        var kernel = NewKernel(null, SetUp(), IssuedSi1(), CreditSi1());

        var requested = OneEvent<EInvoiceSendRequested>(RunOk(kernel, Send("SC-1", Sc)));

        Assert.Equal("SC-1", requested.Invoice.Number);
        Assert.Equal(new EInvoicePrecedingInvoice("MA2600040", Nov5), requested.Invoice.PrecedingInvoice);
    }

    [Fact]
    public void IN28_a_credit_memo_issued_under_SC_1_is_marked_for_auto_send()
    {
        // Only the document's own issued number keeps it from being sent; its invoice's does not.
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true), IssuedSi1()).When(CreditSi1());

        Assert.Single(result.Executed.Events, IsMarker);
    }
}
