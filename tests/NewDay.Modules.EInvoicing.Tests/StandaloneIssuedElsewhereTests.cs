using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md IN-SCM14 (decision S6, #423): a standalone sales credit memo with an
/// <c>issuedNo</c> was issued elsewhere; it is not marked for auto send, and <c>e-invoice.send</c> is refused with the
/// single error <c>e-invoice.issued-elsewhere</c> (posted or reversed), the lasting reason, rather than
/// <c>e-invoice.credit-memo-not-issued</c>, which stays the refusal of one without an issued number (SCM45).
/// </summary>
public sealed class StandaloneIssuedElsewhereTests
{
    private const string IssuedElsewhere = "e-invoice.issued-elsewhere";

    private const string NotIssued = "e-invoice.credit-memo-not-issued";

    private static readonly DateOnly Nov25 = new(2026, 11, 25);

    private static PostStandaloneSalesCreditMemo Standalone(string? issuedNo) =>
        new(Id(), CustomerC, Nov5, "2025-0142", [Line(1m, 100.00m)], OriginalInvoiceDate: new DateOnly(2025, 10, 15)) { IssuedNo = issuedNo };

    [Fact]
    public void IN_SCM14_a_standalone_credit_memo_issued_elsewhere_posts_with_its_issued_number_and_is_not_marked()
    {
        // [SCENARIO] IN-SCM14.
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true)).When(Standalone("MA2600060"));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var posted = Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>());
        Assert.Equal(("SC-1", "MA2600060"), (posted.No, posted.IssuedNo));
        Assert.DoesNotContain(result.Executed.Events, e => e.Event is EInvoiceAutoSendRequested);
        Assert.DoesNotContain(result.Simulated.Events, e => e.Event is EInvoiceAutoSendRequested);
        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is EInvoiceAutoSendRequested);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IN_SCM14_sending_it_is_refused_issued_elsewhere_posted_or_reversed_and_writes_nothing(bool reverse)
    {
        // [SCENARIO] IN-SCM14: one error, e-invoice.issued-elsewhere on documentNo, in simulate and execute.
        var kernel = NewKernel(null, SetUp(), Standalone("MA2600060"));
        if (reverse)
        {
            RunOk(kernel, new ReverseSalesCreditMemo(Id(), "SC-1", Nov25));
        }

        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(SignIn(kernel, Person), CommandPlan.Of(Send("SC-1", Sc)));
        var executed = Run(kernel, Send("SC-1", Sc));

        foreach (var result in new[] { simulated, executed })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((IssuedElsewhere, "documentNo"), (error.Code, error.Field));
            Assert.Empty(result.Events);
        }

        Assert.Equal(log, kernel.Log.Count);
        Assert.Null(OutboundState(kernel, "SC-1", Sc));
    }

    [Fact]
    public void IN_SCM14_control_without_an_issued_number_the_refusal_stays_credit_memo_not_issued()
    {
        // [SCENARIO] IN-SCM14 control (SCM45 unchanged).
        var kernel = NewKernel(null, SetUp(), Standalone(null));

        var error = Assert.Single(Run(kernel, Send("SC-1", Sc)).Errors);

        Assert.Equal((NotIssued, "documentNo"), (error.Code, error.Field));
    }
}
